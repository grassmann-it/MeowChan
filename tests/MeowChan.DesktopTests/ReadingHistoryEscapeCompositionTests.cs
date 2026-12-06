using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReadingHistoryEscapeCompositionTests
{
    [Fact]
    public void ReadingHistoryEscapeStaysWithCompositionAndPlainDialogEscapeDoesNotClose() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        DateTimeOffset now = new(2026, 12, 6, 1, 0, 0, TimeSpan.Zero);
        var entry = new LocalReadingHistoryEntry(new LocalReadingPosition("4chan", "g", "100", "101", 0, null, "Audio"), now);
        Window history = ReadingHistoryWindow.CreateWindow([entry], now, _ => { });
        TextBox plainInput = new();
        Window plain = new() { Content = new Border { Child = plainInput } };
        DialogEscape.Attach(plain);
        try
        {
            history.Show();
            plain.Show();
            Dispatcher.UIThread.RunJobs();
            SearchBox search = Assert.Single(history.GetVisualDescendants().OfType<SearchBox>());
            search.Text = "audio";
            search.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(search.IsKeyboardFocusWithin);
            TextPresenter presenter = Assert.Single(search.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "やまだ");
            KeyEventArgs composing = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            history.RaiseEvent(composing); // Source is the window; focus identifies the composing editor.
            Dispatcher.UIThread.RunJobs();
            Assert.False(composing.Handled);
            Assert.True(history.IsVisible);
            Assert.Equal("audio", search.Text);
            Assert.Equal("やまだ", presenter.PreeditText);

            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            plain.UpdateLayout();
            plainInput.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(plainInput.IsKeyboardFocusWithin);
            TextPresenter plainPresenter = Assert.Single(plainInput.GetVisualDescendants().OfType<TextPresenter>());
            plainPresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
            KeyEventArgs swallowed = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            plain.RaiseEvent(swallowed);
            Dispatcher.UIThread.RunJobs();
            Assert.False(swallowed.Handled);
            Assert.True(plain.IsVisible);
            plainPresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            KeyEventArgs close = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            plain.RaiseEvent(close);
            Assert.True(close.Handled);
            Assert.False(plain.IsVisible);
        }
        finally
        {
            if (history.IsVisible) history.Close();
            if (plain.IsVisible) plain.Close();
        }
    });
}
