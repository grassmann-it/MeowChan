using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.PluginSdk;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruGalleryToolbarLabelsTests
{
    // booru-design-final 3.3/3.4: no post action in row 2. With the Details panel closed the download (icon only, primary) and the post
    // menu sit at the top right of the stage; with the panel shown they live in the panel. The download is visible exactly once.
    [Theory]
    [InlineData("en", 1920)]
    [InlineData("de", 800)]
    public void ThePostActionsMoveBetweenStageAndPanelAndKeepAUsableMenu(string language, int width) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage(language);
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, false,
                BooruUiFixtures.Post("102", BooruOriginalAccess.NotOffered, preview: false),
                BooruUiFixtures.Post("103", preview: false))));
        using BooruPage page = new(harness.Services);
        Window host = new() { Width = width, Height = 670, Content = page };
        try
        {
            host.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("102"));
            ContextGestures.Settle(host);

            // Panel closed: the stage carries the actions.
            Button download = page.View.Gallery.DownloadButton;
            Button more = SidePanelDesignTests.ById<Button>(page, "BooruGalleryActions");
            Assert.True(download.IsEffectivelyVisible && !download.IsEffectivelyEnabled);
            Assert.Contains("primary", download.Classes);
            Assert.Equal(32, download.Bounds.Width, precision: 0);
            Assert.True(ToolTip.GetShowOnDisabled(download));
            Assert.Contains(Texts.T("booru.ui.loadFor", "102"), AutomationProperties.GetHelpText(download));
            Assert.True(more.IsEffectivelyVisible && more.IsEffectivelyEnabled);
            Assert.Equal(Texts.T("booru.toolbar.postActions"), AutomationProperties.GetName(more));
            Assert.Same(download.Parent, more.Parent);
            Assert.True(download.GetVisualAncestors().Contains(page.View.Gallery.Stage));
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), control =>
                control.Name is "BooruGallerySplit" && control.IsEffectivelyVisible);
            Assert.Equal(1, VisibleDownloads());
            // A click hits what was rendered last: draw the changed page first, as a person sees it before clicking.
            ContextGestures.CommitRender(host);
            ContextGestures.Click(more);
            ContextMenu popup = Assert.IsType<ContextMenu>(more.ContextMenu);
            MenuItem[] items = popup.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(new[] { "BooruGalleryOpenPost", "BooruGalleryOpenWindow", "window.fullscreen" },
                items.Select(AutomationProperties.GetAutomationId));
            Assert.All(items, item => Assert.True(item.IsEnabled));
            Assert.Contains("/posts/102", AutomationProperties.GetHelpText(items[0]));

            page.View.Gallery.Move(1);
            ContextGestures.Settle(host);
            Assert.False(popup.IsOpen);
            Assert.False(items[0].Command!.CanExecute(null));
            Assert.Empty(harness.Links.Opened);
            Assert.True(download.IsEffectivelyEnabled);
            Assert.Contains(Texts.T("booru.ui.loadFor", "103"), AutomationProperties.GetHelpText(download));

            // Panel shown: the stage overlay is gone and the panel owns the download and post actions.
            ContextGestures.CommitRender(host);
            ContextGestures.Click(SidePanelDesignTests.ById<ToggleButton>(page, "BooruMediaToggle"));
            ContextGestures.Settle(host);
            Assert.False(download.IsEffectivelyVisible);
            Assert.False(more.IsEffectivelyVisible);
            Button panelDownload = SidePanelDesignTests.ById<Button>(page, "BooruPanelBooruLoad:103");
            Assert.True(panelDownload.IsEffectivelyVisible && panelDownload.IsTabStop);
            Assert.Contains("primary", panelDownload.Classes);
            Assert.Equal(1, VisibleDownloads());
            Button panelMore = SidePanelDesignTests.ById<Button>(page, "BooruPanelPostActions:103");
            Assert.True(panelMore.IsEffectivelyVisible && panelMore.IsTabStop);
            BooruComponentDispatcher.Wait(ContextGestures.ClickStageButtonAsync(host, panelMore));
            ContextMenu panelPopup = Assert.IsType<ContextMenu>(panelMore.ContextMenu);
            Assert.True(panelPopup.IsOpen);
            MenuItem[] panelItems = panelPopup.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(new[] { "gallery.open", "booru.menu.load", BooruWorkbenchView.MenuOpenPost, BooruWorkbenchView.MenuCopyLink,
                "media.copy-booru-tags", "media.menu.group.search", "BooruGalleryOpenWindow", "window.fullscreen" },
                panelItems.Select(AutomationProperties.GetAutomationId));

            // A stale panel menu does nothing after the post changed or another tab is shown.
            page.View.Gallery.Move(-1);
            ContextGestures.Settle(host);
            Assert.False(panelPopup.IsOpen);
            Assert.False(panelItems[0].Command!.CanExecute(null));
            Button again = SidePanelDesignTests.ById<Button>(page, "BooruPanelPostActions:102");
            BooruComponentDispatcher.Wait(ContextGestures.ClickStageButtonAsync(host, again));
            ContextMenu againPopup = Assert.IsType<ContextMenu>(again.ContextMenu);
            Assert.True(againPopup.IsOpen);
            MenuItem[] againItems = againPopup.Items.OfType<MenuItem>().ToArray();
            MenuItem reverseSearch = Assert.Single(MediaMenuBuilder.MenuItems(againPopup),
                item => AutomationProperties.GetAutomationId(item) == "media.menu.reverseSearch");
            Assert.Empty(reverseSearch.Items);
            MenuItem[] searchServices = MediaMenuBuilder.MenuItems(againPopup).Where(item =>
                AutomationProperties.GetAutomationId(item)?.StartsWith("media.menu.reverseSearch.", StringComparison.Ordinal) == true).ToArray();
            Assert.Equal(new[] { "media.menu.reverseSearch.saucenao", "media.menu.reverseSearch.iqdb", "media.menu.reverseSearch.lens" },
                searchServices.Select(AutomationProperties.GetAutomationId));
            page.View.ShowWatchers();
            ContextGestures.Settle(host);
            Assert.All(againItems.Where(item => item.Command != null).Concat(searchServices),
                item => Assert.False(item.Command!.CanExecute(null)));
            Assert.Empty(harness.Links.Opened);

            int VisibleDownloads() => page.GetVisualDescendants().OfType<Button>().Count(button => button.IsEffectivelyVisible
                && (button == page.View.Gallery.DownloadButton || button.Name?.StartsWith("BooruPanelBooruLoad:", StringComparison.Ordinal) == true));
        }
        finally
        {
            host.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void PopoutToolbarHidesOpenWindowAndRelocalizesOpenPostInPlace() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            BooruResultRowView row = new(BooruUiFixtures.Post("102"), Preview: BooruPreviewState.Ready);
            BooruGalleryToolbar toolbar = new("BooruViewer", popout: true);
            toolbar.Present(row, index: 1, count: 3, selected: false);
            Window host = new() { Width = 1600, Height = 120, Content = toolbar };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();

                Button openPost = FindButton(toolbar, "BooruViewerOpenPost");
                Button openWindow = FindButton(toolbar, "BooruViewerOpenWindow");
                Assert.False(openWindow.IsVisible);
                GalleryToolbarActionContent postContent = Assert.IsType<GalleryToolbarActionContent>(openPost.Content);
                Assert.Equal(BuiltInCatalog.English["booru.ui.post.open"], postContent.Text);
                Assert.True(postContent.ShowLabel);

                Texts.SetLanguage("de");
                toolbar.Present(row, index: 1, count: 3, selected: false);
                host.UpdateLayout();

                Assert.Same(postContent, openPost.Content);
                Assert.Equal(BuiltInCatalog.German["booru.ui.post.open"], postContent.Text);
                Assert.Equal(Texts.T("booru.ui.post.openFor", "102"), AutomationProperties.GetName(openPost));
                Assert.True(postContent.ShowLabel);
            }
            finally { host.Close(); }
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    private static Button FindButton(BooruGalleryToolbar toolbar, string name) =>
        Assert.Single(toolbar.GetLogicalDescendants().OfType<Button>(), button => button.Name == name);
}
