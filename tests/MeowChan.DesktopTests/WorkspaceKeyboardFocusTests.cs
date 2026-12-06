using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspaceKeyboardFocusTests
{
    [Fact]
    public void RatingDrawsAnAdornerForTabAndClearsItOnAClickOnTheSameStar() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button previous = new() { Content = "Previous" };
        GalleryDecisionRow rating = new("FocusRating", compact: true, favorite: false, sidebar: true, keyboardInSidebar: true);
        rating.Show(new GalleryDecisionView(1, GalleryDecisionCoverage.None, null, false, true));
        ToggleButton star = rating.StarButtons[0];
        Window window = new() { Width = 480, Height = 240, Content = new StackPanel { Children = { previous, rating } } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            Assert.True(rating.FocusRating());
            Assert.True(star.IsFocused);
            Assert.DoesNotContain(":focus-visible", star.Classes);
            Assert.Empty(VisibleRings(window));

            Assert.True(previous.Focus());
            Click(window, star);
            Assert.True(star.IsFocused);
            Assert.DoesNotContain(":focus-visible", star.Classes);
            Assert.Empty(VisibleRings(window));

            Assert.True(previous.Focus());
            Tab(window);
            Assert.True(star.IsFocused);
            Assert.Contains(":focus-visible", star.Classes);
            WorkspaceFocusRing ring = Assert.Single(VisibleRings(window));
            Visual target = Assert.IsAssignableFrom<Visual>(AdornerLayer.GetAdornedElement(ring));
            Assert.Contains(star, target.GetSelfAndVisualAncestors());
            Assert.Equal(new Thickness(1), ring.BorderThickness);
            Assert.Equal(star.CornerRadius, ring.CornerRadius);
            Assert.False(ring.IsHitTestVisible);

            Click(window, star);
            Assert.True(star.IsFocused);
            Assert.Empty(VisibleRings(window));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SelectedPostSegmentUsesAFillAndShowsAFocusRingOnlyAfterTab() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaSidebarTabs tabs = new("FocusSegments");
        tabs.Localize();
        Button previous = new() { Content = "Previous" };
        Window window = new() { Width = 480, Height = 240, Content = new StackPanel { Children = { previous, tabs.Row } } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Assert.True(tabs.Post.IsChecked);
            ContentPresenter presenter = Assert.Single(tabs.Post.GetVisualDescendants().OfType<ContentPresenter>(),
                part => part.Name == "PART_ContentPresenter");
            object? Token(string key) => window.FindResource(window.ActualThemeVariant, key);
            Assert.Equal(ColorOf(Token("Workspace.AccentSurface")), ColorOf(presenter.Background));
            Assert.Equal(ColorOf(Token("Workspace.ControlBorder")), ColorOf(presenter.BorderBrush));
            Assert.Equal(new Thickness(1), presenter.BorderThickness);

            Click(window, tabs.Post, release: false);
            Assert.True(tabs.Post.IsFocused);
            Assert.Empty(VisibleRings(window));
            window.MouseUp(tabs.Post.TranslatePoint(new Rect(tabs.Post.Bounds.Size).Center, window)!.Value, MouseButton.Left);
            tabs.SelectTags(false);

            Assert.True(previous.Focus());
            Tab(window);
            Assert.True(tabs.Post.IsFocused);
            Assert.Single(VisibleRings(window));
            Assert.Equal(ColorOf(Token("Workspace.AccentSurface")), ColorOf(presenter.Background));
        }
        finally { window.Close(); }
    });

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static IEnumerable<WorkspaceFocusRing> VisibleRings(Window window) =>
        window.GetVisualDescendants().OfType<WorkspaceFocusRing>().Where(ring => ring.IsEffectivelyVisible);

    private static void Tab(Window window)
    {
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        ContextGestures.Settle(window);
    }

    private static void Click(Window window, Control target, bool release = true)
    {
        Point center = Assert.IsType<Point>(target.TranslatePoint(new Rect(target.Bounds.Size).Center, window));
        window.MouseDown(center, MouseButton.Left);
        if (release) window.MouseUp(center, MouseButton.Left);
        ContextGestures.Settle(window);
    }
}
