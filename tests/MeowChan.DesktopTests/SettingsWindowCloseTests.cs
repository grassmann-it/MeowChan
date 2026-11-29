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
}
