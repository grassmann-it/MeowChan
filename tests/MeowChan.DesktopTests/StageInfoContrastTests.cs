using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class StageInfoContrastTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void OverlayPresenterUsesTheMediaPalette(bool light, bool white) => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        using RenderTargetBitmap bitmap = new(new PixelSize(320, 320));
        using (var drawing = bitmap.CreateDrawingContext())
            drawing.FillRectangle(white ? Brushes.White : Brushes.Black, new Rect(0, 0, 320, 320));
        var stage = InspectorStagePicture.Create("TestStage", docked: true);
        stage.Describe("", "image.png", "", canOpen: true, mediumKey: "image");
        stage.ShowPicture(bitmap, _ => { }, playable: false, 120, 120, mediumKey: "image");
        var window = new Window { Width = 320, Height = 420, Content = stage,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            var info = stage.InfoToggle;
            Assert.DoesNotContain("media-header-action", info.Classes);
            Assert.Equal(new Size(28, 28), info.Bounds.Size);
            var face = Assert.Single(info.GetVisualDescendants().OfType<ContentPresenter>(),
                p => p.Name == "PART_ContentPresenter");
            Assert.Equal(Token("Workspace.MediaOverlayScrim"), ColorOf(face.Background));
            Assert.Equal(Token("Workspace.OnMediaOverlayScrim"), ColorOf(face.Foreground));
            Assert.True(info.Focus(NavigationMethod.Tab));
            Assert.NotNull(info.FocusAdorner);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.MouseMove(info.TranslatePoint(new Rect(info.Bounds.Size).Center, window)!.Value);
            ContextGestures.Settle(window);
            Assert.Equal(Token("Workspace.MediaOverlayScrimHover"), ColorOf(face.Background));
            window.MouseMove(new Point(1, 1));
            info.IsChecked = true;
            ContextGestures.Settle(window);
            Assert.Equal(Token("Workspace.MediaOverlayScrimPressed"), ColorOf(face.Background));

            Color Token(string key) => ColorOf(info.FindResource(info.ActualThemeVariant, key));
            static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
        }
        finally { stage.ReleasePicture(); window.Close(); }
    });
}
