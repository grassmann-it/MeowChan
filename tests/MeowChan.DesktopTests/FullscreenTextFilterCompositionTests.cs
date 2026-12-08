using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Views.Settings;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FullscreenTextFilterCompositionTests
{
    [Fact]
    public void WorkViewTextFilterKeepsEscapeDuringCompositionEvenInFullscreen() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var overview = new WorkViewOverviewControl();
        Window window = new() { Content = overview };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.WindowState = WindowState.FullScreen;
            overview.EnsureLoaded();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            TextBox filter = (TextBox)typeof(WorkViewOverviewControl)
                .GetField("_filter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overview)!;
            overview.SetTextFilter("downloads");
            Assert.True(filter.Focus(NavigationMethod.Tab));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(filter.IsKeyboardFocusWithin);
            Assert.Same(filter, window.FocusManager!.GetFocusedElement());
            TextPresenter presenter = Assert.Single(filter.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");

            // The shell's tunnel guard must fire before the fullscreen fallback at the end of Escape routing.
            Assert.True(MainWindow.EscapeBelongsToTextComposition(filter));
            KeyEventArgs composing = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            filter.RaiseEvent(composing);
            Assert.False(composing.Handled);
            Assert.Equal("downloads", overview.TextFilter);
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.Same(filter, window.FocusManager.GetFocusedElement());

            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            Assert.False(MainWindow.EscapeBelongsToTextComposition(filter));
            KeyEventArgs plain = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            filter.RaiseEvent(plain);
            Assert.True(plain.Handled);
            Assert.Equal("", overview.TextFilter);
            Assert.Equal(WindowState.FullScreen, window.WindowState); // Filter first, fullscreen second.
            Assert.Same(filter, window.FocusManager.GetFocusedElement());

            string shell = File.ReadAllText(Path.GetFullPath(Path.Combine(
                Path.GetDirectoryName(ThisFile())!, "../..", "Desktop/Shell/MainWindow.Fullscreen.cs")));
            int handler = shell.IndexOf("private void OnShellKeyDown(", StringComparison.Ordinal);
            Assert.True(handler >= 0);
            int guard = shell.IndexOf("if (escape && EscapeBelongsToTextComposition(e.Source)) return;", handler, StringComparison.Ordinal);
            int exit = shell.IndexOf("if (WindowState == WindowState.FullScreen) { e.Handled = true; LeaveFullscreen(); return; }", handler, StringComparison.Ordinal);
            Assert.True(guard >= handler && exit > guard, $"Shell Escape composition guard={guard}, fullscreen exit={exit}.");
        }
        finally { window.Close(); }
    });

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
