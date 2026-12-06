using Avalonia.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BottomDockSettingsTests
{
    [Fact]
    public void InterfaceHasNoBottomDockControlsOrResetEntries() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new() { WorkspaceMode = "Advanced" };
        using SettingsEditor editor = new(config, _ => Task.CompletedTask) { IsAvailable = true };
        foreach (string name in new[] { "BottomDockHeading", "BottomDockDefaultHeightInput", "BottomDockMinHeightInput",
            "BottomDockMaxHeightPercentInput", "GalleryMinPictureHeightInput" })
        {
            Assert.Null(editor.FindControl<Control>(name));
            Assert.DoesNotContain(name, editor.ResettableInputNames);
        }
    });
}
