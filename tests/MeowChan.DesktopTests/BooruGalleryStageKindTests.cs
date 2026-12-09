using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruGalleryStageKindTests
{
    [Theory]
    [InlineData(1280)]
    [InlineData(1920)]
    public void StageBadgeMatchesTheCurrentPostAndItsRevealState(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, Post("101", ".webm"), Post("102", ".gif"), Post("103", ".jpg"))));
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = width, Height = 880 };
        try
        {
            window.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(window);

            BooruGalleryPanel gallery = page.View.Gallery;
            Border badge = Assert.Single(gallery.GetVisualDescendants().OfType<Border>(),
                border => border.Name == "BooruGalleryStageKind");
            TextBlock label = Assert.IsType<TextBlock>(badge.Child);
            Assert.False(badge.IsHitTestVisible);
            Assert.True(badge.IsEffectivelyVisible);
            Assert.Equal(Texts.T("media.tile.kind.video"), label.Text);

            Control selection = SidePanelDesignTests.ById<Control>(page, "BooruGalleryStageSelect");
            page.View.RestoreMediaSidebar(false);
            ContextGestures.Settle(window);
            Assert.True(selection.IsEffectivelyVisible);
            Assert.True(badge.TranslatePoint(default, gallery.Stage)!.Value.X
                >= selection.TranslatePoint(new Point(selection.Bounds.Width, 0), gallery.Stage)!.Value.X);
            page.View.RestoreMediaSidebar(true);
            ContextGestures.Settle(window);
            Assert.False(selection.IsEffectivelyVisible);
            Assert.True(badge.IsEffectivelyVisible);

            gallery.Treatment = _ => BooruPreviewTreatment.Blur;
            gallery.RefreshPreviewTreatment();
            Assert.False(badge.IsEffectivelyVisible);
            Assert.True(gallery.Stage.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.True(badge.IsEffectivelyVisible);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(badge.IsEffectivelyVisible);

            gallery.Treatment = _ => BooruPreviewTreatment.Hide;
            gallery.RefreshPreviewTreatment();
            Assert.False(badge.IsEffectivelyVisible);

            gallery.Treatment = _ => BooruPreviewTreatment.Show;
            gallery.Move(1);
            Assert.True(badge.IsEffectivelyVisible);
            Assert.Equal(Texts.T("media.tile.kind.gif"), label.Text);
            gallery.Move(1);
            Assert.False(badge.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    });

    private static BooruPostView Post(string id, string extension)
    {
        BooruPost post = BooruUiFixtures.Post(id).Post;
        return BooruPostView.From(post with
        {
            Media = post.Media!.Select(media => media.Role == BooruMediaRole.Original ? media with { Extension = extension } : media).ToArray()
        });
    }
}
