using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using AvaloniaPath = Avalonia.Controls.Shapes.Path;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SearchFieldVisualQuickWinTests
{
    [Theory, InlineData(false), InlineData(true)]
    public void ScopeChipSeparatesTheLabelAndShowsMenuState(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SearchScopeChip chip = new();
        SearchBox search = new() { ScopeChip = chip };
        Window window = new()
        {
            Width = 480, Height = 200,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = new StackPanel { Children = { search } }
        };

        try
        {
            Show(window);
            var content = Assert.IsType<StackPanel>(chip.Content);
            var label = Assert.IsType<TextBlock>(content.Children[0]);
            var chevron = Assert.IsType<AvaloniaPath>(content.Children[1]);
            var divider = Assert.IsType<Border>(content.Children[2]);
            Assert.Equal(FontWeight.SemiBold, label.FontWeight);
            Assert.Equal(1, divider.Width);
            Assert.Equal(16, divider.Height);
            Assert.False(divider.IsHitTestVisible);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(divider));
            AssertBrush(divider, "Workspace.Line.Strong", divider.Background);
            Assert.Equal(RelativePoint.Center, chevron.RenderTransformOrigin);

            AssertTint("Workspace.Muted");
            Assert.Null(chevron.RenderTransform);
            window.MouseMove(Center(chip, window));
            Assert.True(chip.IsPointerOver);
            AssertTint("Workspace.Text");

            chip.IsEnabled = false;
            AssertTint("Workspace.Muted");
            Assert.Equal(0.75, chip.Opacity);
            window.MouseMove(new Point(10, 160));
            chip.IsEnabled = true;
            Assert.Equal(1, chip.Opacity);

            chip.ShowMenu();
            var menu = Assert.IsType<ContextMenu>(chip.OpenMenu);
            Assert.True(menu.IsOpen);
            AssertTint("Workspace.Accent");
            Point rotated = chevron.RenderTransform!.Value.Transform(new Point(1, 0));
            Assert.Equal(-1, rotated.X, precision: 6);
            Assert.Equal(0, rotated.Y, precision: 6);

            menu.Close();
            Assert.Null(chip.OpenMenu);
            AssertTint("Workspace.Muted");
            Assert.Null(chevron.RenderTransform);

            chip.Scopes = [SearchScope.Media];
            window.UpdateLayout();
            Assert.False(chevron.IsEffectivelyVisible);
            Assert.True(divider.IsEffectivelyVisible);

            void AssertTint(string resource)
            {
                AssertBrush(label, resource, label.Foreground);
                AssertBrush(chevron, "Workspace.Muted", chevron.Stroke);
            }
        }
        finally { window.Close(); }
    });

    [Theory, InlineData(false), InlineData(true)]
    public void SearchBoxKeepsDirectPathsAndShowsFocusHoverAndPressedFeedback(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SearchBox search = new() { Text = "lamp", ResultText = "12" };
        Button other = new();
        Window window = new()
        {
            Width = 480, Height = 200,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = new StackPanel { Children = { other, search } }
        };

        try
        {
            Show(window);
            var icon = Assert.IsType<AvaloniaPath>(search.InnerLeftContent);
            Button clear = search.ClearButton;
            var cross = Assert.IsType<AvaloniaPath>(clear.Content);
            var tail = Assert.IsType<StackPanel>(search.InnerRightContent);
            TextBlock count = Assert.Single(tail.Children.OfType<TextBlock>(), part => part.Name == "SearchBoxCount");
            Assert.Contains("tnum", count.Classes);
            FontFeature tabular = Assert.Single(Assert.IsType<FontFeatureCollection>(count.FontFeatures));
            FontFeature expected = FontFeature.Parse("tnum");
            Assert.Equal(expected.Tag, tabular.Tag);
            Assert.Equal(expected.Value, tabular.Value);
            Assert.True(clear.TryFindResource("Workspace.Shape.Radius.Micro", out object? radius));
            Assert.Equal(Assert.IsType<CornerRadius>(radius), clear.CornerRadius);

            Assert.True(other.Focus(NavigationMethod.Tab));
            AssertBrush(icon, "Workspace.Muted", icon.Stroke);
            Assert.True(search.Focus(NavigationMethod.Tab));
            Assert.True(search.IsKeyboardFocusWithin);
            AssertBrush(icon, "Workspace.Text", icon.Stroke);
            Assert.True(other.Focus(NavigationMethod.Tab));
            AssertBrush(icon, "Workspace.Muted", icon.Stroke);

            AssertBrush(cross, "Workspace.Muted", cross.Stroke);
            window.MouseMove(Center(clear, window));
            Assert.True(clear.IsPointerOver);
            AssertBrush(cross, "Workspace.Text", cross.Stroke);
            window.MouseMove(new Point(10, 160));
            Assert.False(clear.IsPointerOver);
            AssertBrush(cross, "Workspace.Muted", cross.Stroke);

            Assert.True(clear.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.True(clear.IsPressed);
            AssertBrush(cross, "Workspace.Text", cross.Stroke);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.False(clear.IsPressed);
            AssertBrush(cross, "Workspace.Muted", cross.Stroke);
        }
        finally { window.Close(); }
    });

    private static void Show(Window window)
    {
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Point Center(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void AssertBrush(Control control, string key, IBrush? actual)
    {
        Assert.True(control.TryFindResource(key, control.ActualThemeVariant, out object? resource), key);
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color, Assert.IsAssignableFrom<ISolidColorBrush>(actual).Color);
    }
}
