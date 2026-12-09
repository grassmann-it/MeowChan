using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruPreviewPrivacyKeyboardTests
{
    [Theory]
    [InlineData("Grid")]
    [InlineData("List")]
    [InlineData("Gallery")]
    public void NavigationMovesFocusAndDetailsWithPrivacyOnAndOff(string viewName) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(pages: 1, perPage: 12);
            BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
            BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
            using BooruPage page = new(new BooruWorkbenchServices(harness.Search, harness.Queue, harness.Watchers,
                harness.Previews, harness.Clock) { Content = content });
            Window window = new() { Content = page, Width = 1280, Height = 720 };
            window.Show();
            try
            {
                var mode = Enum.Parse<BooruResultView>(viewName);
                bool gallery = mode == BooruResultView.Gallery;
                page.View.RestoreMediaSidebar(open: true);
                if (!gallery) page.View.SetResultView(mode, save: false);
                page.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                await BooruTestSupport.SettleAsync(page.Model.Search);
                if (gallery) Assert.True(page.View.OpenGallery("101"));
                ContextGestures.Settle(window);

                ToggleButton privacy = SidePanelDesignTests.ById<ToggleButton>(page.View.Header, "BooruPreviewPrivacy");
                TextBlock detailsTitle = SidePanelDesignTests.ById<TextBlock>(page, "BooruMediaTitle");
                Assert.True(Hit("101").Focus());
                string[] unmasked = Navigate();

                ContextGestures.Click(privacy);
                Assert.True(content.PreviewPrivacyEnabled);
                Assert.Same(Hit("101"), window.FocusManager?.GetFocusedElement());
                await BooruTestSupport.WaitAsync(() => Preview() is not null, "the masked first result preview");
                BooruPreviewPresentation preview = Assert.IsType<BooruPreviewPresentation>(Preview());
                Border picture = Assert.IsType<Border>(preview.Children[0]);
                Assert.IsType<BlurEffect>(picture.Effect);
                Assert.True(preview.Focus(NavigationMethod.Tab));
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.Null(picture.Effect);
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.IsType<BlurEffect>(picture.Effect);
                Assert.Same(preview, window.FocusManager?.GetFocusedElement());
                Assert.Equal(unmasked, Navigate());

                Assert.True(preview.Focus(NavigationMethod.Tab));
                ContextGestures.Click(privacy);
                Assert.False(content.PreviewPrivacyEnabled);
                Assert.Same(Hit("101"), window.FocusManager?.GetFocusedElement());
                Assert.Equal(unmasked, Navigate());
                Assert.Single(harness.Search.Searches);

                Control Hit(string id) => gallery ? page.View.Gallery.Stage
                    : SidePanelDesignTests.ById<Border>(page, "BooruResult:" + id);

                BooruPreviewPresentation? Preview() => gallery ? page.View.Gallery.Presentation
                    : Hit("101").GetVisualDescendants().OfType<BooruPreviewPresentation>().SingleOrDefault();

                string[] Navigate()
                {
                    List<string> visited = [];
                    if (mode != BooruResultView.List)
                    {
                        Move(PhysicalKey.ArrowRight, "102");
                        Move(PhysicalKey.ArrowLeft, "101");
                    }
                    Assert.NotEqual("101", Move(PhysicalKey.ArrowDown));
                    Move(PhysicalKey.ArrowUp, "101");
                    Assert.NotEqual("101", Move(PhysicalKey.PageDown));
                    Move(PhysicalKey.PageUp, "101");
                    Move(PhysicalKey.End, "112");
                    Move(PhysicalKey.Home, "101");
                    return visited.ToArray();

                    string Move(PhysicalKey key, string? expected = null)
                    {
                        window.KeyPressQwerty(key, RawInputModifiers.None);
                        window.KeyReleaseQwerty(key, RawInputModifiers.None);
                        ContextGestures.Settle(window);
                        string id = Assert.IsType<string>(page.View.CursorPostId);
                        if (expected is not null) Assert.Equal(expected, id);
                        if (gallery) Assert.Equal(id, page.View.Gallery.CurrentPostId);
                        Assert.True(Hit(id).IsKeyboardFocusWithin);
                        Assert.True(detailsTitle.IsEffectivelyVisible);
                        Assert.Equal(Texts.T("booru.ui.post.title", id), detailsTitle.Text);
                        visited.Add(id);
                        return id;
                    }
                }
            }
            finally { window.Close(); }
        });
}
