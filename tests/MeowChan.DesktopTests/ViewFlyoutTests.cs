using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ViewFlyoutTests
{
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
            Assert.True(previous.Focus());
            view.Show(anchor);
            ContextGestures.Settle(window);
            Assert.Same(previous, savedFocus.GetValue(view));
            Assert.True(view.Surface.IsKeyboardFocusWithin);
        }
    });
}
