using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

/// <summary>
/// booru-design-final 3.3 and commit 3: the selection has one visible place per view (the Details panel's header, the stage while the
/// panel is closed, the hits) and a purpose (the chip in row 2 downloads the selected originals or clears the selection).
/// </summary>
[Collection("Booru exact navigation")]
public sealed class BooruSelectionChipTests
{
    // Astra's counter-case: two other posts are marked, the shown one is not. The panel's check box is empty, the chip says 2, and
    // the panel's download loads only the shown post.
    [Fact]
    public void OtherMarksDoNotCheckThePanelAndThePanelDownloadLoadsOnlyTheShownPost() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 3);
        Search(model, view);
        Mark(view, "101");
        Mark(view, "103");
        Assert.True(Hit(view, "102").Focus(NavigationMethod.Directional));
        Settle(window);

        BooruMediaSidebar sidebar = Sidebar(view);
        CheckBox select = ById<CheckBox>(sidebar, "BooruMediaSelect");
        Assert.False(select.IsChecked);
        Assert.True(select.IsTabStop);
        Assert.Equal(24, select.Bounds.Width, precision: 0);
        Assert.Equal(Texts.T("booru.panel.select", "102"), AutomationProperties.GetName(select));
        Assert.StartsWith(Texts.T("media.tile.selected"), Assert.IsType<string>(ToolTip.GetTip(select)));
        Button chip = ById<Button>(view, "BooruSelectionBar");
        Assert.True(chip.IsEffectivelyVisible);
        Assert.Equal("2", ById<TextBlock>(view, "BooruSelectionCount").Text);
        Assert.Equal(MediaLibraryCatalog.SelectionCount(2), AutomationProperties.GetName(chip));

        Button download = ById<Button>(sidebar, "BooruPanelBooruLoad:102");
        ContextGestures.Click(download);
        BooruComponentDispatcher.WaitUntil(() => harness.Queue.Loads.Count == 1, "the single download of the shown post");
        Settle(window);
        Assert.Equal("102", Assert.Single(harness.Queue.Loads).PostId);

        // The header's check box toggles the same mark as Space on the hit; the chip follows.
        ContextGestures.Click(select);
        Settle(window);
        Assert.True(ById<CheckBox>(Hit(view, "102"), "BooruSelect:102").IsChecked);
        Assert.Equal("3", ById<TextBlock>(view, "BooruSelectionCount").Text);
        Assert.True(ById<CheckBox>(Sidebar(view), "BooruMediaSelect").IsChecked);
    });

    [Fact]
    public void TheSelectionSurvivesSwitchingListGridGalleryAndBack() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 3);
        Search(model, view);
        Mark(view, "102");
        TextBlock count = ById<TextBlock>(view, "BooruSelectionCount");

        view.SetResultView(BooruResultView.Grid, save: false);
        Settle(window);
        Assert.True(ById<CheckBox>(Hit(view, "102"), "BooruSelect:102").IsChecked);
        Assert.Equal("1", count.Text);

        Assert.True(view.OpenGallery("102"));
        Settle(window);
        Assert.True(view.Gallery.SelectBox.IsChecked);
        Assert.True(ById<CheckBox>(Sidebar(view), "BooruMediaSelect").IsChecked);
        // The panel is open: the stage carries no selection of its own.
        Assert.False(view.Gallery.SelectBox.IsEffectivelyVisible);
        Assert.Equal("1", count.Text);

        view.SetResultView(BooruResultView.List, save: false);
        Settle(window);
        Assert.True(ById<CheckBox>(Hit(view, "102"), "BooruSelect:102").IsChecked);
        Assert.False(ById<CheckBox>(Hit(view, "101"), "BooruSelect:101").IsChecked);
        Assert.Equal("1", count.Text);
    });

    [Fact]
    public void ANewPageStartsWithoutOldMarksAndTheChipSlotStaysReserved() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 2, perPage: 2);
        Search(model, view);
        Control slot = ById<Control>(view, "BooruSelectionSlot");
        Button chip = ById<Button>(view, "BooruSelectionBar");
        Assert.True(slot.IsVisible);
        Assert.False(chip.IsVisible);
        Mark(view, "101");
        Assert.True(chip.IsEffectivelyVisible);

        BooruComponentDispatcher.Wait(model.Search.GoToPageAsync(2));
        BooruComponentDispatcher.WaitUntil(() => model.Search.View.Rows.Any(row => row.Post.PostId == "201"), "page 2");
        Settle(window);
        Assert.True(slot.IsVisible);
        Assert.False(chip.IsVisible);
        Assert.False(ById<CheckBox>(Hit(view, "201"), "BooruSelect:201").IsChecked);
    });

    // One single-post download per loadable marked row on this page; none for a restricted original.
    [Fact]
    public void DownloadingTheSelectedOriginalsLoadsEachLoadableMarkOnce() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"),
                BooruUiFixtures.Post("102", BooruOriginalAccess.Restricted), BooruUiFixtures.Post("103"))));
        Search(model, view);
        foreach (string id in new[] { "101", "102", "103" }) Mark(view, id);
        Button chip = ById<Button>(view, "BooruSelectionBar");
        ContextMenu menu = OpenSelection();
        MenuItem download = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "booru.selection.download");
        Assert.Equal(Texts.Count("booru.selection.download", 2), download.Header);
        Assert.True(download.Command!.CanExecute(null));
        Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == "booru.selection.clear");
        BooruResultActionsTests.Click(download);
        BooruComponentDispatcher.WaitUntil(() => harness.Queue.Loads.Count == 2, "the two loadable originals");
        Settle(window);
        Assert.Equal(new[] { "101", "103" }, harness.Queue.Loads.Select(load => load.PostId).Order());

        // "Clear selection" empties the marks; the chip hides, its slot stays.
        Assert.False(menu.IsOpen);
        menu = OpenSelection();
        MenuItem clear = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "booru.selection.clear");
        BooruResultActionsTests.Click(clear);
        Settle(window);
        Assert.False(chip.IsVisible);
        Assert.Equal(2, harness.Queue.Loads.Count);
        Assert.All(new[] { "101", "102", "103" },
            id => Assert.False(ById<CheckBox>(Hit(view, id), "BooruSelect:" + id).IsChecked));

        ContextMenu OpenSelection()
        {
            Assert.True(chip.IsEffectivelyVisible);
            ContextGestures.Click(chip);
            ContextMenu opened = Assert.IsType<ContextMenu>(chip.ContextMenu);
            Assert.True(opened.IsOpen);
            PopupContentAssertions.Rendered(opened, "Booru selection menu");
            return opened;
        }
    });

    [Fact]
    public void WithoutALoadableMarkTheDownloadSaysWhy() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", BooruOriginalAccess.Restricted),
                BooruUiFixtures.Post("102"))));
        Search(model, view);
        Mark(view, "101");
        Button chip = ById<Button>(view, "BooruSelectionBar");
        ContextGestures.Click(chip);
        ContextMenu menu = Assert.IsType<ContextMenu>(chip.ContextMenu);
        MenuItem download = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "booru.selection.download");
        Assert.False(download.Command!.CanExecute(null));
        Assert.Contains(Texts.T("booru.selection.downloadNone"), AutomationProperties.GetHelpText(download));
        menu.Close();
        Assert.Empty(harness.Queue.Loads);
    });

    /// <summary>Space on the focused hit marks it (r24's selection key), as the person does it.</summary>
    private static void Mark(BooruWorkbenchView view, string postId)
    {
        Border hit = Hit(view, postId);
        ContextGestures.KeyStroke(hit, Key.Space, PhysicalKey.Space);
        Assert.True(ById<CheckBox>(Hit(view, postId), "BooruSelect:" + postId).IsChecked);
    }
}
