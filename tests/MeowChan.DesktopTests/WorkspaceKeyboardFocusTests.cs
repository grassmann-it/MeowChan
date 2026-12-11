using Avalonia;
using Avalonia.Automation;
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
using Ursa.Controls;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspaceKeyboardFocusTests(ITestOutputHelper output)
{
    [Fact]
    public void ToolbarOverflowPreservesMouseAndKeyboardFocusWhenAnActionMoves() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        WorkspaceFocusInput.Install();
        Button leading = new() { Content = "Leading", Width = 72 };
        Button action = new() { Content = "Action", Width = 100 };
        ToolBar.SetOverflowMode(leading, OverflowMode.Never);
        ToolBar.SetOverflowMode(action, OverflowMode.AsNeeded);
        ActionToolBar toolbar = new() { FitToMeasuredSlot = true, Items = { leading, action } };
        Window window = new() { Width = 148, Height = 240, Content = new StackPanel { Children = { toolbar } } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            ToggleButton more = Assert.IsAssignableFrom<ToggleButton>(toolbar.More);
            Assert.True(more.IsEffectivelyVisible);

            Click(window, more);
            Assert.True(action.IsFocused);
            Assert.DoesNotContain(":focus-visible", action.Classes);
            string expanded = ResizeWithFocusTrace(window, 420);
            Assert.Contains(action, toolbar.DirectHost!.Children);
            Assert.False(more.IsChecked);
            Assert.True(action.IsFocused, expanded);
            Assert.DoesNotContain(":focus-visible", action.Classes);

            string collapsed = ResizeWithFocusTrace(window, 148);
            Assert.True(toolbar.IsInOverflow(action), collapsed);
            Assert.True(more.IsFocused, collapsed);
            Assert.DoesNotContain(":focus-visible", more.Classes);
            Assert.True(leading.Focus());
            Tab(window);
            Assert.True(more.IsFocused);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(action.IsFocused);
            Assert.Contains(":focus-visible", action.Classes);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(more.IsFocused);
            Assert.Contains(":focus-visible", more.Classes);

            Press(window, Key.Enter, PhysicalKey.Enter);
            string expandedByKeyboard = ResizeWithFocusTrace(window, 420);
            Assert.Contains(action, toolbar.DirectHost!.Children);
            Assert.False(more.IsChecked);
            Assert.True(action.IsFocused, expandedByKeyboard);
            Assert.Contains(":focus-visible", action.Classes);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void OpeningAFilterMovesFocusIntoItsFieldAndEscapeReturnsToTheToggle() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        WorkspaceFocusInput.Install();
        Button previous = new() { Content = "Previous" };
        FilterToggleButton toggle = new();
        TextBox field = new() { Text = "draft" };
        Border surface = new() { IsVisible = false, Child = field };
        StackPanel host = new() { Children = { previous, toggle, surface } };
        FilterSurfaceController controller = new(host, toggle, surface, () => false, drivesVisibility: true, overlay: false);
        Window window = new() { Width = 480, Height = 240, Content = host };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Click(window, toggle);
            Assert.True(controller.IsOpen && field.IsFocused);
            Assert.DoesNotContain(":focus-visible", field.Classes);
            Assert.Equal("draft", field.Text);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(controller.IsOpen);
            Assert.True(toggle.IsFocused);
            Assert.Contains(":focus-visible", toggle.Classes);

            Assert.True(previous.Focus());
            Tab(window);
            Assert.True(toggle.IsFocused);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(controller.IsOpen && field.IsFocused);
            Assert.Contains(":focus-visible", field.Classes);
        }
        finally { window.Close(); }
    });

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
            Thickness focusThickness = Assert.IsType<Thickness>(window.FindResource(window.ActualThemeVariant, "Workspace.FocusRing.InsetThickness"));
            Assert.Equal(new Thickness(2), focusThickness);
            Assert.Equal(focusThickness, ring.BorderThickness);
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
        WorkspaceFocusInput.Install();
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
            RecordFocus(window, "before Tab");
            Tab(window);
            string afterTab = RecordFocus(window, "after Tab");
            WorkspaceFocusRing[] rings = VisibleRings(window).ToArray();
            output.WriteLine($"Visible focus rings after Tab={rings.Length}; adorned elements=" +
                string.Join(", ", rings.Select(ring => DescribeElement(AdornerLayer.GetAdornedElement(ring)))));
            Assert.True(tabs.Post.IsFocused, afterTab);
            WorkspaceFocusRing ring = Assert.Single(rings);
            Assert.Same(tabs.Post, AdornerLayer.GetAdornedElement(ring));
            Assert.Equal(ColorOf(Token("Workspace.FocusRing")), ColorOf(ring.BorderBrush));
            Assert.Equal(ColorOf(Token("Workspace.AccentSurface")), ColorOf(presenter.Background));
        }
        finally { window.Close(); }
    });

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static IEnumerable<WorkspaceFocusRing> VisibleRings(Window window) =>
        window.GetVisualDescendants().OfType<WorkspaceFocusRing>().Where(ring => ring.IsEffectivelyVisible);

    private string ResizeWithFocusTrace(Window window, double width)
    {
        string before = RecordFocus(window, $"before resizing to {width} DIP");
        BooruReviewTestPlatform.Resize(window, width);
        ContextGestures.Settle(window);
        string after = RecordFocus(window, $"after layout at {width} DIP");
        return $"{before}{Environment.NewLine}{after}";
    }

    private string RecordFocus(Window window, string phase)
    {
        IInputElement? focused = window.FocusManager?.GetFocusedElement();
        TopLevel? root = focused is Visual visual ? TopLevel.GetTopLevel(visual) : null;
        string state = $"{phase}: client width={window.ClientSize.Width}, active={window.IsActive}, " +
            $"focused={DescribeElement(focused)}, focus root={root?.GetType().Name ?? "<none>"}, " +
            $"input={WorkspaceFocusInput.Current}, focus-visible={(focused as Control)?.Classes.Contains(":focus-visible")}";
        output.WriteLine(state);
        return state;
    }

    private static string DescribeElement(object? element) => element is Control control
        ? $"{control.GetType().Name}(Name={control.Name}, AutomationId={AutomationProperties.GetAutomationId(control)}, " +
            $"Content={(control as ContentControl)?.Content})"
        : element?.GetType().Name ?? "<none>";

    private static void Tab(Window window) => Press(window, Key.Tab, PhysicalKey.Tab);

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        TopLevel root = window.FocusManager?.GetFocusedElement() is Visual focused ? TopLevel.GetTopLevel(focused) ?? window : window;
        root.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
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
