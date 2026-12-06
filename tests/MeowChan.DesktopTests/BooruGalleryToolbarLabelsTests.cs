using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop.Booru;
using MeowChan.PluginSdk;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruGalleryToolbarLabelsTests
{
    [Theory]
    [InlineData("en", 1920)]
    [InlineData("de", 800)]
    public void TheInlineSplitKeepsAUsablePostMenuWhenTheOriginalIsUnavailable(string language, int width) =>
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

            Button download = page.View.Gallery.DownloadButton;
            Button more = SidePanelDesignTests.ById<Button>(page, "BooruGalleryActions");
            Assert.True(download.IsEffectivelyVisible && !download.IsEffectivelyEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(download));
            Assert.Contains(Texts.T("booru.ui.loadFor", "102"), AutomationProperties.GetHelpText(download));
            Assert.True(more.IsEffectivelyVisible && more.IsEffectivelyEnabled);
            Assert.Equal(Texts.T("booru.toolbar.postActions"), AutomationProperties.GetName(more));
            Assert.Same(download.Parent, more.Parent);
            Assert.DoesNotContain(page.View.Gallery.GetLogicalDescendants().OfType<Button>(), button =>
                button.Name is "BooruGalleryOpenPost" or "BooruGalleryOpenWindow");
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
