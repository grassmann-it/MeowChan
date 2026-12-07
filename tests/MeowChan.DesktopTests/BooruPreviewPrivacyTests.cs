using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruPreviewPrivacyTests
{
    [Fact]
    public void PrivacyIsSessionOnlyAndLeavesTheHardFilterUnchanged()
    {
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruContentProfileSnapshot snapshot = new(BooruContentProfileState.Ready, rules, new(3, rules));
        BooruWorkspaceContent first = new(snapshot);
        BooruWorkspaceContent second = new(snapshot);
        BooruPostClaim explicitPost = new("danbooru", "42", BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e");

        Assert.Equal(BooruPreviewTreatment.Show, first.PreviewTreatmentForAllowed(sensitive: true));
        Assert.False(first.Allows(explicitPost));
        first.SetPreviewPrivacy(true);
        Assert.Equal(BooruPreviewTreatment.Blur, first.PreviewTreatmentForAllowed(sensitive: false));
        Assert.False(first.Allows(explicitPost));
        Assert.False(second.PreviewPrivacyEnabled);
        Assert.Same(snapshot, first.Snapshot);

        rules = rules with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
        first.Publish(new(BooruContentProfileState.Ready, rules, new(4, rules)));
        Assert.Equal(BooruPreviewTreatment.Hide, first.PreviewTreatmentForAllowed(sensitive: true));
        Assert.Equal(BooruPreviewTreatment.Blur, first.PreviewTreatmentForAllowed(sensitive: false));
        first.SetPreviewPrivacy(false);
        Assert.Equal(BooruPreviewTreatment.Hide, first.PreviewTreatmentForAllowed(sensitive: true));
        Assert.Equal(BooruPreviewTreatment.Show, first.PreviewTreatmentForAllowed(sensitive: false));
    }

    [Fact]
    public void MaskedPicturesCanRenderOnEachOwningDispatcher()
    {
        for (int i = 0; i < 2; i++)
            BooruComponentDispatcher.Run(() =>
            {
                using IDisposable platform = BooruReviewTestPlatform.Enter();
                BooruPreviewPresentation preview = new(new Border());
                preview.SetTreatment(BooruPreviewTreatment.Blur);
                Border picture = Assert.IsType<Border>(preview.Children[0]);
                Assert.Equal(22d, Assert.IsType<BlurEffect>(picture.Effect).Radius);
            });
    }

    [Fact]
    public void PreviewRevealIsMomentaryAndRechecksAuthorization() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        bool mayReveal = true;
        BooruPreviewPresentation preview = new(new Border { Background = Brushes.Blue }, () => mayReveal);
        Border picture = Assert.IsType<Border>(preview.Children[0]);
        Window window = new() { Content = preview, Width = 400, Height = 300 };
        window.Show();
        try
        {
            preview.SetTreatment(BooruPreviewTreatment.Blur);
            Dispatcher.UIThread.RunJobs();
            Assert.IsType<BlurEffect>(picture.Effect);
            Assert.True(preview.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Meta);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Meta);
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.Null(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            mayReveal = false;
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            preview.SetTreatment(BooruPreviewTreatment.Hide);
            Assert.Equal(0d, picture.Opacity);
            Assert.False(preview.Focusable);
            preview.SetTreatment(BooruPreviewTreatment.Show);
            Assert.Equal(1d, picture.Opacity);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void DefaultsRevisionKeepsSavedBindingsAndYieldsToAnExistingV(ShortcutPlatform platform)
    {
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 43);
        var space = new KeyEventArgs { Key = Key.Space };
        var v = new KeyEventArgs { Key = Key.V };
        var defaults = EffectiveShortcutBindings.Build(platform: platform);
        Assert.True(defaults.Matches(space, CommandCatalog.BooruSelectResult, "booru"));
        Assert.False(defaults.Matches(space, CommandCatalog.BooruRevealPreview, "booru"));
        Assert.True(defaults.Matches(v, CommandCatalog.BooruRevealPreview, "booru"));
        Assert.False(defaults.Matches(v, CommandCatalog.BooruSelectResult, "booru"));
        Assert.False(defaults.Matches(new() { Key = Key.V, KeyModifiers = KeyModifiers.Meta }, CommandCatalog.BooruRevealPreview, "booru"));

        foreach (var (id, context) in new[]
        {
            ("booru.preview-privacy", "booru"), ("gallery.previous", CommandCatalog.BooruInlineGallery),
            ("gallery.rotate", CommandCatalog.BooruViewer)
        })
        {
            var saved = new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("V")]).Set("booru.tabs.new", []);
            string before = saved.Raw.GetRawText();
            var migrated = EffectiveShortcutBindings.Build(saved, platform);
            Assert.Equal(before, saved.Raw.GetRawText());
            Assert.True(migrated.Matches(v, id, context));
            Assert.Empty(migrated.For("booru.tabs.new"));
            ShortcutIssue issue = Assert.Single(migrated.Issues);
            Assert.Equal("defaultYields", issue.Reason?.Code);
            Assert.False(issue.BlocksSave);
            Assert.True(migrated.Matches(space, CommandCatalog.BooruSelectResult, context));
            Assert.False(migrated.Matches(v, CommandCatalog.BooruRevealPreview, context));
            Assert.True(migrated.Matches(v, CommandCatalog.BooruRevealPreview, "tagging"));
            if (context == "booru")
                Assert.False(migrated.Matches(v, CommandCatalog.BooruRevealPreview, CommandCatalog.BooruInlineGallery));
            else
                Assert.True(migrated.Matches(v, CommandCatalog.BooruRevealPreview, "booru"));
        }

        var savedArrow = new ShortcutBindingsSection().Set("booru.preview-privacy", [ShortcutGesture.Parse("Left")]);
        var arrow = new KeyEventArgs { Key = Key.Left };
        var withArrow = EffectiveShortcutBindings.Build(savedArrow, platform);
        Assert.Empty(withArrow.Issues);
        Assert.True(withArrow.Matches(arrow, "booru.preview-privacy", "booru"));
        Assert.True(withArrow.Matches(arrow, "gallery.previous", CommandCatalog.BooruInlineGallery));
    }

    [Theory]
    [InlineData("List")]
    [InlineData("Grid")]
    [InlineData("Gallery")]
    public void MaskedResultSelectionAndRevealAreIndependentInEveryResultView(string viewName) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(perPage: 1);
            using BooruPage page = new(MaskedServices(harness));
            Window window = new() { Content = page, Width = 1280, Height = 720 };
            window.Show();
            try
            {
                page.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                await BooruTestSupport.SettleAsync(page.Model.Search);
                var resultView = Enum.Parse<BooruResultView>(viewName);
                bool gallery = resultView == BooruResultView.Gallery;
                if (gallery) Assert.True(page.View.OpenGallery("101"));
                else page.View.SetResultView(resultView, save: false);
                ContextGestures.Settle(window);

                var status = SidePanelDesignTests.ById<TextBlock>(page, "BooruSelectionCount");
                Assert.False(status.IsEffectivelyVisible);
                ContextGestures.KeyStroke(Hit(), Key.Space, PhysicalKey.Space);
                Assert.True(status.IsEffectivelyVisible);
                var preview = await PreviewAsync();
                var picture = Assert.IsType<Border>(preview.Children[0]);
                Assert.IsType<BlurEffect>(picture.Effect);

                Assert.True(Hit().Focus());
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.Null(picture.Effect);
                Assert.True(status.IsEffectivelyVisible);
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                Assert.IsType<BlurEffect>(picture.Effect);
                Assert.True(status.IsEffectivelyVisible);

                ContextGestures.KeyStroke(preview, Key.Space, PhysicalKey.Space);
                Assert.False(status.IsEffectivelyVisible);
                Assert.IsType<BlurEffect>(Assert.IsType<Border>((await PreviewAsync()).Children[0]).Effect);
                Assert.Empty(harness.Queue.Loads);

                Control Hit() => gallery ? page.View.Gallery.Stage
                    : Assert.Single(page.GetVisualDescendants().OfType<Border>(), card => card.Name == "BooruResult:101");
                async Task<BooruPreviewPresentation> PreviewAsync()
                {
                    await BooruTestSupport.WaitAsync(() => Hit().GetVisualDescendants().OfType<BooruPreviewPresentation>().Any(), "the masked preview");
                    return Assert.Single(Hit().GetVisualDescendants().OfType<BooruPreviewPresentation>());
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SeparateViewerKeepsSpaceForSelectionAndClearsRevealWhenPictureLosesFocus() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            harness.Serve(perPage: 1);
            using BooruPage page = new(MaskedServices(harness));
            Window owner = new() { Content = page, Width = 1280, Height = 720 };
            owner.Show();
            try
            {
                page.ShowQuery("cat");
                await page.Model.Search.SubmitAsync();
                await BooruTestSupport.SettleAsync(page.Model.Search);
                Assert.True(page.View.OpenResultViewer("101"));
                var viewer = Assert.Single(owner.OwnedWindows.OfType<BooruResultViewerWindow>());
                try
                {
                    viewer.PlatformImpl!.Activated?.Invoke();
                    ContextGestures.Settle(viewer);
                    var stage = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryViewer>());
                    var preview = Assert.Single(viewer.GetVisualDescendants().OfType<BooruPreviewPresentation>());
                    var picture = Assert.IsType<Border>(preview.Children[0]);
                    var selection = Assert.Single(viewer.GetVisualDescendants().OfType<CheckBox>(), box => box.Name == "BooruViewerSelect");

                    ContextGestures.KeyStroke(stage, Key.Space, PhysicalKey.Space);
                    Assert.True(selection.IsChecked);
                    Assert.IsType<BlurEffect>(picture.Effect);
                    viewer.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
                    Assert.Null(picture.Effect);
                    Assert.True(selection.IsChecked);
                    Assert.True(selection.Focus());
                    Assert.IsType<BlurEffect>(picture.Effect);
                    viewer.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
                    Assert.True(selection.IsChecked);
                }
                finally
                {
                    viewer.Close();
                    await viewer.Cleanup;
                }
            }
            finally { owner.Close(); }
        });

    private static BooruWorkbenchServices MaskedServices(BooruUiHarness harness)
    {
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        content.SetPreviewPrivacy(true);
        return new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
    }

    [Fact]
    public void PreviewFollowsRebindingAndAnUnboundPreviewShowsOnlyPointerHelp() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        var preview = new BooruPreviewPresentation(new Border()) { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        var picture = Assert.IsType<Border>(preview.Children[0]);
        Window window = new()
        {
            Content = new Grid { Background = Brushes.Transparent, Children = { preview } },
            Width = 400, Height = 300
        };
        window.Show();
        try
        {
            ShortcutService.Publish(before.Set(CommandCatalog.BooruRevealPreview, [ShortcutGesture.Parse("J")]));
            preview.SetTreatment(BooruPreviewTreatment.Blur);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("booru.previewPrivacy.reveal", "J"), ToolTip.GetTip(preview));
            Assert.True(preview.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.Null(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);

            ShortcutService.Publish(before.Set(CommandCatalog.BooruRevealPreview, []));
            preview.SetTreatment(BooruPreviewTreatment.Blur);
            Assert.Equal(Texts.T("booru.previewPrivacy.revealPointer"), ToolTip.GetTip(preview));
            Assert.Equal(ToolTip.GetTip(preview), AutomationProperties.GetName(preview));
            window.MouseMove(new Point(50, 50));
            window.MouseMove(new Point(60, 50));
            Assert.Null(picture.Effect);
            window.MouseMove(new Point(300, 50));
            Assert.IsType<BlurEffect>(picture.Effect);
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(before);
        }
        return Task.CompletedTask;
    });
}
