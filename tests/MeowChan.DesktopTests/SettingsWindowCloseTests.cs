using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsWindowCloseTests
{
    [Fact]
    public void ClosingADirtySettingsWindowAsksAndCanKeepTheDraft() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new();
        SettingsWindow window = new(config);
        window.Show();
        try
        {
            window.Editor.RecheckTimer = config.RecheckTimer + 1;
            Assert.True(window.Editor.HasUnsavedChanges);
            window.Close();
            Assert.True(window.IsVisible);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(candidate => candidate.IsVisible), "discard confirmation");
            Window prompt = Assert.Single(window.OwnedWindows.Where(candidate => candidate.IsVisible));
            Button keep = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, Texts.T("dialog.keepEditing")));
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.IsEnabled && !prompt.IsVisible, "settings discard veto");
            Assert.True(window.Editor.HasUnsavedChanges);
            Assert.Equal(config.RecheckTimer + 1, window.Editor.RecheckTimer);
        }
        finally { window.CloseWithoutAsking(); }
    });

    [Theory]
    [InlineData("DownloadPathInput", "different-downloads")]
    [InlineData("BandwidthInput", "11")]
    [InlineData("ParallelDownloadsInput", "12")]
    [InlineData("ParallelDownloadsInput", "invalid")]
    public void ClosingWithOnlyAnUngroupedDownloadDraftAsksAndKeepsTheDraft(string field, string draft) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SettingsWindow window = new(new Config { BandwidthLimiter = 10 * 1024 * 1024, MaxParallelDownloads = 3 });
        window.Show();
        try
        {
            Control input = window.Editor.FindControl<Control>(field)!;
            Assert.False(window.Editor.HasUnsavedChanges);
            if (input is TextBox text) text.Text = draft;
            else Assert.IsAssignableFrom<NumericUpDown>(input).Text = draft;
            window.Close();
            Assert.True(window.IsVisible);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(candidate => candidate.IsVisible), "discard confirmation");
            Window prompt = Assert.Single(window.OwnedWindows, candidate => candidate.IsVisible);
            Button keep = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, Texts.T("dialog.keepEditing")));
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.IsEnabled && !prompt.IsVisible, "settings discard veto");
            Assert.True(window.Editor.HasUnsavedChanges);
            Assert.Equal(draft, input is TextBox path ? path.Text : ((NumericUpDown)input).Text);
        }
        finally { window.CloseWithoutAsking(); }
    });
}
