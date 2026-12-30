using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Booru;

namespace MeowChan.DesktopTests;

// Astra 8: a person's own binding wins over a default. The Booru stage takes C for "faster" only while no command of that surface has the key.
[Collection("Avalonia global state")]
public sealed class BooruSpeedKeyClaimTests
{
    private static KeyEventArgs C() => new() { Key = Key.C, KeyModifiers = KeyModifiers.None, Source = new Border() };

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
