using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaHeaderResizeTests
{
    [Fact]
    public void ViewRemainsOnTheToolbarAndKeepsKeyboardFocusAsTheHeaderNarrows() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage("fr");
            MediaPage page = new(_ => throw new InvalidOperationException("The toolbar does not read the library.")) { IsAvailable = true };
            Window window = new() { Width = 1920, Height = 750, Content = page };
            try
            {
                page.ApplyWorkView(WorkView.Barebones, viewChanged: true);
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Button tool = page.LayoutButton;
                Assert.True(tool.Focus(NavigationMethod.Tab));
                foreach (double width in new[] { 760d, 490d, 1200d, 490d, 760d })
                {
                    page.ToolbarRow.MaxWidth = width;
                    ContextGestures.Settle(window);
                    Assert.Equal(width, page.ToolbarRow.Bounds.Width);
                    Assert.True(tool.IsEffectivelyVisible && tool.IsKeyboardFocusWithin);
                    Assert.DoesNotContain("media.toolbar.layout", page.HeaderMoreIds);
                }

                ContextGestures.KeyStroke(tool, Key.Space, PhysicalKey.Space);
                Assert.True(page.MediaView.IsOpen);
                var focused = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
                ContextGestures.KeyStroke(focused, Key.Escape, PhysicalKey.Escape);
                Assert.False(page.MediaView.IsOpen);
                Assert.Same(tool, window.FocusManager.GetFocusedElement());
            }
            finally
            {
                window.Close();
                page.EndLifetime();
                Texts.SetLanguage(previousLanguage);
            }
        });

}
