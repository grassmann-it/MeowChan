using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

// ui-ne4 (Opus screen review r14, 06.12.2026, findings 6, 7, 11): the gallery's chrome beside the open side panel. The footer is one even surface
// (no seam where the picture ends), the rating is shown once (the panel's row, not the badge on the picture as well) and the pager stays on the
// toolbar's centre whatever the right region carries. The live check in light and dark is the gallery-toolbar smoke (RequirePostPanelChrome).
[Collection("Gallery viewer construction")]
public sealed class GalleryPanelChromeTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFooterSurfaceIsOpaqueBesideADockedPanelInBothThemesAndTranslucentOtherwise(bool light)
    {
        Assert.Equal(255, GalleryViewer.OverlaySurfaceAlpha(light, panelDocked: true));
        byte over = GalleryViewer.OverlaySurfaceAlpha(light, panelDocked: false);
        Assert.InRange(over, 200, 254); // still translucent over the picture
        Assert.Equal(light ? 238 : 232, over);
    }

    [Fact]
    public void TheRatingBadgeStandsBackWhileThePanelShowsTheRatingAndComesBackWithoutIt() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(Exercise());

        static async Task<bool> Exercise()
        {
            await using GalleryViewer viewer = new();
            Set(viewer, "_entry", Entry());
            viewer.SetFavorite(false);
            viewer.SetRating(3, null);
            Border badge = viewer.RatingIndicator!;
            Assert.True(badge.IsVisible);
            Assert.True(viewer.FavoriteIndicator.IsVisible);
            Assert.False(viewer.RatingBadgeSuppressedByPanel);

            Set(viewer, "_contextOpen", true); // the Post segment's favourite and rating row is on the screen
            Assert.True(viewer.DecisionRowVisible);
            typeof(GalleryViewer).GetMethod("UpdateFavoriteIndicators", Fields)!.Invoke(viewer, null);
            Assert.True(viewer.RatingBadgeSuppressedByPanel);
            Assert.False(badge.IsVisible);
            Assert.False(viewer.NativeRatingIndicator!.IsVisible);
            // One heart on the screen: the panel's row carries the toggle.
            Assert.False(viewer.FavoriteIndicator.IsVisible);
            Assert.False(viewer.NativeFavoriteIndicator.IsVisible);

            Set(viewer, "_contextOpen", false);
            typeof(GalleryViewer).GetMethod("UpdateFavoriteIndicators", Fields)!.Invoke(viewer, null);
            Assert.False(viewer.RatingBadgeSuppressedByPanel);
            Assert.True(badge.IsVisible);
            Assert.True(viewer.FavoriteIndicator.IsVisible);
            return true;
        }
    });

    // The right region is wider than half the bar with its labels (a slideshow button, the Layout button), narrower without them: the panel
    // drops the labels until the middle region (the pager) stands on the bar's centre, in every mode.
    [Fact]
    public void ThePagerStaysOnTheCentreByDroppingRightLabelsBeforeItMoves() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        GalleryToolbarPanel bar = new() { Width = 1000 };
        Border Block(double width) => new() { Width = width, Height = 32 };
        GalleryToolbarActionContent slideshow = new(Block(16), new string('S', 24)) { LabelGap = 4 };
        GalleryToolbarActionContent layout = new(Block(16), new string('L', 12)) { LabelGap = 8 };
        StackPanel right = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 16, Children =
            { Block(330), new Button { Content = slideshow }, new Button { Content = layout } } };
        Border middle = Block(100);
        bar.Children.Add(Block(200));
        bar.Children.Add(middle);
        bar.Children.Add(right);
        Window host = new() { Width = 1000, Height = 200, Content = bar };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Assert.InRange(Math.Abs(middle.Bounds.Center.X - bar.Bounds.Width / 2), 0, 1);
            Assert.True(right.Bounds.Left >= middle.Bounds.Right + 8);

            // An owner that wants the icon alone is never overruled by the room.
            layout.AllowLabel = false;
            host.Width = 2400; bar.Width = 2400;
            host.UpdateLayout();
            Assert.False(layout.ShowLabel);
            Assert.InRange(Math.Abs(middle.Bounds.Center.X - bar.Bounds.Width / 2), 0, 1);
        }
        finally { host.Close(); }
    });

    // An edge region wider than half the bar minus half the pager minus the gap (here 460 > (1000 - 100) / 2 - 8 = 442) cannot leave the pager on the
    // centre: the bar wraps the pager onto its own centred row instead of letting it dodge sideways.
    [Fact]
    public void ThePagerWrapsToItsOwnCentredRowInsteadOfDodgingWhenAnEdgeIsTooWide() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Border Block(double width) => new() { Width = width, Height = 32 };
        GalleryToolbarPanel bar = new() { Width = 1000, WrapWhenNarrow = true, WrapToKeepCentre = true };
        Border middle = Block(100);
        bar.Children.Add(Block(100));
        bar.Children.Add(middle);
        bar.Children.Add(Block(460)); // fits beside the pager in total (660 of 1000) but not symmetrically (460 > 450 - 8)
        Window host = new() { Width = 1000, Height = 300, Content = bar };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Assert.InRange(Math.Abs(middle.Bounds.Center.X - bar.Bounds.Width / 2), 0, 1);
            Assert.True(middle.Bounds.Top >= 32, "the pager stands on its own row");
        }
        finally { host.Close(); }
    });

    private static void Set(GalleryViewer viewer, string field, object? value) => typeof(GalleryViewer).GetField(field, Fields)!.SetValue(viewer, value);

    private static GalleryEntry Entry()
    {
        MediaAssetReference asset = new("a", "m", "original", "a.png", "/x/a.png", 1, new string('a', 64), "", "a.png", true);
        MediaAssetSnapshot manifest = new("dir", MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "g", "42"), "dir", "a"), manifest, asset, null, null, false, false);
    }
}
