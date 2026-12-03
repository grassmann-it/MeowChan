using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;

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
            Assert.Null(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            mayReveal = false;
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.IsType<BlurEffect>(picture.Effect);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            preview.SetTreatment(BooruPreviewTreatment.Hide);
            Assert.Equal(0d, picture.Opacity);
            Assert.False(preview.Focusable);
            preview.SetTreatment(BooruPreviewTreatment.Show);
            Assert.Equal(1d, picture.Opacity);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
