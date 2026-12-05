using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// Tom 05.12.2026 (ux-fable-details-actions): the two quiet Booru gallery toolbar actions ("Open post in browser" and
// "Open in new window") use GalleryToolbarActionContent like Download, showing their label while the toolbar has room
// and dropping to their icon when narrow while keeping their tooltip and accessible name.
[Collection("Localization")]
public sealed class BooruGalleryToolbarLabelsTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void OpenPostAndOpenWindowShowLabelsWhenWideAndDropThemWhenNarrowKeepingNamesAndTooltips(string language)
        => BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage(language);
            try
            {
                BooruResultRowView row = new(BooruUiFixtures.Post("102"), Preview: BooruPreviewState.Ready);
                BooruGalleryToolbar toolbar = new("BooruGallery");
                toolbar.Present(row, index: 1, count: 3, selected: false);
                Window host = new() { Width = 1800, Height = 120, Content = toolbar };
                try
                {
                    host.Show();
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();

                    Button download = toolbar.Download;
                    Button openPost = FindButton(toolbar, "BooruGalleryOpenPost");
                    Button openWindow = FindButton(toolbar, "BooruGalleryOpenWindow");
                    GalleryToolbarPanel panel = Assert.IsType<GalleryToolbarPanel>(toolbar.Child);

                    Assert.Contains("subtle", openPost.Classes);
                    Assert.Contains("gallery-toolbar-action", openPost.Classes);
                    Assert.DoesNotContain("icon-only", openPost.Classes);
                    Assert.Equal("external-link", IconButtons.KeyOf(openPost));

                    Assert.Contains("subtle", openWindow.Classes);
                    Assert.Contains("gallery-toolbar-action", openWindow.Classes);
                    Assert.DoesNotContain("icon-only", openWindow.Classes);
                    Assert.Equal("monitor", IconButtons.KeyOf(openWindow));

                    GalleryToolbarActionContent downloadContent = Assert.IsType<GalleryToolbarActionContent>(download.Content);
                    GalleryToolbarActionContent postContent = Assert.IsType<GalleryToolbarActionContent>(openPost.Content);
                    GalleryToolbarActionContent windowContent = Assert.IsType<GalleryToolbarActionContent>(openWindow.Content);
                    Assert.Equal(Texts.T("booru.ui.post.open"), postContent.Text);
                    Assert.Equal(Texts.T("booru.gallery.openWindow"), windowContent.Text);
                    Assert.True(downloadContent.ShowLabel);
                    Assert.True(postContent.ShowLabel);
                    Assert.True(windowContent.ShowLabel);

                    string postName = Texts.T("booru.ui.post.openFor", "102");
                    string windowName = Texts.T("booru.gallery.openWindow");
                    Assert.Equal(postName, AutomationProperties.GetName(openPost));
                    Assert.Equal(windowName, AutomationProperties.GetName(openWindow));
                    string postTip = Assert.IsType<string>(ToolTip.GetTip(openPost));
                    Assert.Contains("/posts/102", postTip, StringComparison.Ordinal);
                    Assert.Equal(windowName, ToolTip.GetTip(openWindow));

                    Control navigation = panel.Children[1];
                    Assert.InRange(Math.Abs(navigation.Bounds.Center.X - panel.Bounds.Width / 2), 0, 1);
                    Assert.True(panel.Children[2].Bounds.Left >= navigation.Bounds.Right + 8);

                    BooruReviewTestPlatform.Resize(host, 520);
                    Assert.Same(postContent, openPost.Content);
                    Assert.Same(windowContent, openWindow.Content);
                    Assert.False(postContent.ShowLabel);
                    Assert.False(windowContent.ShowLabel);
                    Assert.Equal(postName, AutomationProperties.GetName(openPost));
                    Assert.Equal(windowName, AutomationProperties.GetName(openWindow));
                    Assert.Equal(postTip, ToolTip.GetTip(openPost));
                    Assert.Equal(windowName, ToolTip.GetTip(openWindow));

                    BooruReviewTestPlatform.Resize(host, 1800);
                    Assert.Same(postContent, openPost.Content);
                    Assert.Same(windowContent, openWindow.Content);
                    Assert.True(postContent.ShowLabel);
                    Assert.True(windowContent.ShowLabel);
                }
                finally { host.Close(); }
            }
            finally { Texts.SetLanguage(previousLanguage); }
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
