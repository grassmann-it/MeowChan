using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Booru;

namespace MeowChan.DesktopTests;

// Astra 8: a person's own binding wins over a default. The Booru stage takes C for "faster" only while no command of that surface has the key.
[Collection("Avalonia global state")]
public sealed class BooruSpeedKeyClaimTests
{
    [Theory]
    [InlineData("FavoritesStage")]
    [InlineData("FilenameSearchStage")]
    public void DialogPreviewFRestoresItsOwnWindowBeforeEscapeDismissesThePreview(string name) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using DialogMediaStage stage = new(name, new InspectorMediaGrid(), new ThumbnailDecodeGate(1),
                new(), "archive", openPicture: name == "FavoritesStage");
            stage.EnableDecisions();
            stage.IsVisible = true;
            Window dialog = new() { Content = stage };
            try
            {
                dialog.Show();
                void PressF()
                {
                    var press = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F };
                    stage.RaiseEvent(press);
                    Assert.True(press.Handled);
                    stage.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.F });
                }
                PressF();
                Assert.Equal(WindowState.FullScreen, dialog.WindowState);
                PressF();
                Assert.Equal(WindowState.Normal, dialog.WindowState);
                PressF();
                Assert.True(stage.Dismiss());
                Assert.Equal(WindowState.Normal, dialog.WindowState);
                Assert.True(stage.IsVisible);
                dialog.WindowState = WindowState.FullScreen;
                PressF();
                Assert.Equal(WindowState.Normal, dialog.WindowState);
            }
            finally { dialog.Close(); }
        });

    private static KeyEventArgs C() => new() { Key = Key.C, KeyModifiers = KeyModifiers.None, Source = new Border() };

    [Theory]
    [InlineData(Key.X, "media.rating.clear", -1)]
    [InlineData(Key.C, "media.rating.set-3", 1)]
    public void DialogRatingBindingsTakePriorityOnlyWhenTheStageOffersRatings(Key key, string command, int step) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var previous = ShortcutService.CurrentSection;
            using DialogMediaStage stage = new("FavoritesStage", new InspectorMediaGrid(), new ThumbnailDecodeGate(1),
                new(), "archive", openPicture: true);
            KeyEventArgs input = new() { Key = key, Source = stage };
            try
            {
                ShortcutService.Publish(new ShortcutBindingsSection());
                Assert.Equal(step, StageVideoKeys.SpeedStep(input, stage.OwnerClaims));
                ShortcutService.Publish(new ShortcutBindingsSection().Set(command, [ShortcutGesture.Parse(key.ToString())]));
                // A custom binding can already suppress speed in an unspecified context.
                // Check the dialog's own claim separately, before and after enabling ratings.
                bool Matches(string id) => CommandBindings.Matches(input, id);
                Assert.False(stage.OwnerClaims(Matches));
                stage.EnableDecisions();
                Assert.True(stage.OwnerClaims(Matches));
                Assert.Null(StageVideoKeys.SpeedStep(input, stage.OwnerClaims));
                ShortcutService.Publish(new ShortcutBindingsSection());
                Assert.False(stage.OwnerClaims(Matches));
                Assert.Equal(step, StageVideoKeys.SpeedStep(input, stage.OwnerClaims));
            }
            finally { ShortcutService.Publish(previous); }
        });

    [Fact]
    public void AResultSelectionKeyBoundToCIsNotTakenByTheSpeedCommand() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var previous = ShortcutService.CurrentSection;
        try
        {
            Assert.Equal(1, StageVideoKeys.SpeedStep(C(), BooruInlinePlayback.OwnerClaims));
            ShortcutService.Publish(new ShortcutBindingsSection().Set(CommandCatalog.BooruSelectResult, [ShortcutGesture.Parse("C")]));
            Assert.Null(StageVideoKeys.SpeedStep(C(), BooruInlinePlayback.OwnerClaims));
        }
        finally { ShortcutService.Publish(previous); }
    });

    [Theory]
    [InlineData("media.queue.add")]
    [InlineData("media.rating.set-3")]
    [InlineData("media.details")]
    public void ADownloadsStageCommandBoundToCIsNotTakenByTheSpeedCommand(string command) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var previous = ShortcutService.CurrentSection;
        try
        {
            Assert.Equal(1, StageVideoKeys.SpeedStep(C(), MainWindow.InspectorStageOwnerClaims));
            ShortcutService.Publish(new ShortcutBindingsSection().Set(command, [ShortcutGesture.Parse("C")]));
            Assert.Null(StageVideoKeys.SpeedStep(C(), MainWindow.InspectorStageOwnerClaims));
        }
        finally { ShortcutService.Publish(previous); }
    });
}
