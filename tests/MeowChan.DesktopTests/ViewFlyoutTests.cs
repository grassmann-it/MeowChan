using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ViewFlyoutTests
{
    [Fact]
    public void MediaDisclosureExposesItsStateWithoutAnOverlappingHoverTip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var section = new MediaInfoSection(MediaInfoSectionKind.File, "media.fact.file");
        section.Present(() => new TextBlock { Text = "file.jpg" });
        var header = section.Header;
        Assert.Null(ToolTip.GetTip(header));
        Assert.True(header.IsChecked);
        section.Restore(false);
        Assert.False(header.IsChecked);
    });

    [Fact]
    public void HidingTheAnchorPageReleasesLightDismissBeforeTheNextClick()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        Button anchor = new() { Content = "View" };
        Border page = new() { Child = anchor };
        Button nextPage = new() { Content = "Next page", IsVisible = false };
        Window window = new() { Width = 640, Height = 480, Content = new StackPanel { Children = { page, nextPage } } };
        ViewFlyout view = new("TestView", () => new([], new(LayoutMenuRowKind.Action, "reset", "")),
            _ => { }, ViewFlyout.MoreId, () => { });
        int clicks = 0;
        nextPage.Click += (_, _) => clicks++;
        try
        {
            window.Show();
            view.Show(anchor);
            ContextGestures.Settle(window);
            Assert.True(view.IsOpen);
            page.IsVisible = false;
            nextPage.IsVisible = true;
            ContextGestures.Settle(window);
            Assert.False(view.IsOpen);
            Point click = nextPage.TranslatePoint(new Point(nextPage.Bounds.Width / 2, nextPage.Bounds.Height / 2), window)!.Value;
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            Assert.Equal(1, clicks);
        }
        finally
        {
            view.Dispose();
            window.Close();
        }
    });

    [Fact]
    public void RefreshRebuildsChangedRowsAndRestoresFocusToTheSurvivingOption()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button anchor = new();
        Window window = new() { Width = 640, Height = 480, Content = anchor };
        LayoutMenuRow reset = new(LayoutMenuRowKind.Action, "reset", "");
        LayoutMenuRow right = new(LayoutMenuRowKind.Choice, "right", "Right");
        LayoutMenuRow bottom = new(LayoutMenuRowKind.Choice, "bottom", "Bottom");
        ViewRow row = new("Dock", ViewRowKind.Segment, [right, bottom]);
        ViewFlyoutModel model = new([new("view.name", [row]), new("view.name", [ViewRow.Switch(
            new(LayoutMenuRowKind.Toggle, "extra", "Extra"))])], reset);
        ViewFlyout view = new("TestView", () => model, _ => { }, ViewFlyout.MoreId, () => { });
        try
        {
            window.Show();
            view.Show(anchor);
            ContextGestures.Settle(window);
            Control oldRight = view.EditorOf(right.Id)!;
            Assert.True(oldRight.Focus());

            model = new([new("view.name", [row with { Options = [right with { Label = "Right dock" }, bottom] }]),
                model.Groups[1]], reset);
            view.Refresh();
            Assert.Same(oldRight, view.EditorOf(right.Id));
            Assert.Equal("Right dock", Assert.IsType<ToggleButton>(oldRight).Content);

            model = new([new("view.name", [row with { Options = [right] }]), model.Groups[1]], reset);
            view.Refresh();
            Assert.Null(view.EditorOf(bottom.Id));
            Assert.NotSame(oldRight, view.EditorOf(right.Id));
            Assert.True(view.EditorOf(right.Id)!.IsFocused);

            model = new([new("view.name", [row with { Options = [bottom] }])], reset);
            view.Refresh();
            Assert.Null(view.EditorOf("extra"));
            Assert.Null(view.EditorOf(right.Id));
            Assert.True(view.EditorOf(bottom.Id)!.IsFocused);
            Assert.Equal(2, view.Surface.Children.Count);
        }
        finally
        {
            view.Dispose();
            window.Close();
        }
    });

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 8)]
    public void OverlayRadiusFollowsShapeAndClosingReleasesThePreviousFocus(double scale, double radius)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button previous = new(), anchor = new(), other = new();
        Window window = new() { Width = 640, Height = 480, Content = new StackPanel { Children = { previous, anchor, other } } };
        ViewFlyout view = new("TestView", () => new([], new(LayoutMenuRowKind.Action, "reset", "")),
            _ => { }, ViewFlyout.MoreId, () => { });
        FieldInfo savedFocus = typeof(ViewFlyout).GetField("_focusAtOpen", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            var tokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Light, new(ShapeScale: scale)).Tokens!;
            window.Resources[DesignTokenKeys.ShapeRadiusOverlay] = (tokens.Shape with { OverlayDip = 8 * scale }).Overlay;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Open();
            var presenter = Assert.IsType<FlyoutPresenter>(view.Surface.FindAncestorOfType<FlyoutPresenter>());
            Assert.Equal(new CornerRadius(radius), presenter.CornerRadius);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            ContextGestures.Settle(window);
            Assert.False(view.IsOpen);
            Assert.True(anchor.IsFocused);
            Assert.Null(savedFocus.GetValue(view));

            Open();
            Assert.True(other.Focus(NavigationMethod.Pointer));
            view.Hide();
            ContextGestures.Settle(window);
            Assert.True(other.IsFocused);
            Assert.Null(savedFocus.GetValue(view));

            Open();
            view.EditorOf("view.all")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(view.IsOpen);
            Assert.Null(savedFocus.GetValue(view));
        }
        finally
        {
            view.Dispose();
            window.Close();
        }

        void Open()
        {
            Assert.True(previous.Focus(NavigationMethod.Tab));
            view.Show(anchor);
            ContextGestures.Settle(window);
            Assert.Same(previous, savedFocus.GetValue(view));
            BooruComponentDispatcher.WaitUntil(() => view.IsOpen && view.Surface.IsKeyboardFocusWithin,
                "focus to enter the opened view flyout");
        }
    });
}
