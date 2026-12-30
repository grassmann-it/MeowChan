using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

// E2: the Booru bar's open state, view and height are changed directly by the Booru view while an already built Settings page keeps its draft.
// A save of something else must not roll them back, and an explicit change of the boxes must still take effect.
[Collection("Avalonia global state")]
public sealed class SettingsBooruBarBaselineTests
{
    private static void Save(SettingsEditor editor)
    {
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the settings save"));
        Assert.False(editor.HasError, editor.ErrorMessage);
    }

    [Fact]
    public void BooruBarChangedInTheViewSurvivesAnUnrelatedSaveAndAnExplicitChangeStillWorks() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var profile = new TempDirectory();
        Config live = new() { DownloadPath = Path.Combine(profile.Path, "media") };
        // The session host merges the draft into the latest live configuration and writes the merge (DesktopSessionHost.ApplySettingsAdmittedCoreAsync).
        var editor = new SettingsEditor(live, draft =>
        {
            Config merged = live.Clone();
            merged.CopySettingsFieldsFrom(draft);
            merged.SaveConfig(profile.Path);
            return Task.CompletedTask;
        }) { IsAvailable = true };
        try
        {
            // The Booru view opens the bar, switches it to the list and drags it higher while the built Settings page stays open.
            live.BooruGalleryDockOpen = !live.BooruGalleryDockOpen;
            live.BooruGalleryDockView = BooruGalleryDockView.List;
            live.BooruGalleryDockHeight = 411;
            bool open = live.BooruGalleryDockOpen;

            editor.ControlsIdleHideMs = (editor.ControlsIdleHideMs ?? 3000) + 500;
            Save(editor);
            Assert.Equal(open, live.BooruGalleryDockOpen);
            Assert.Equal(BooruGalleryDockView.List, live.BooruGalleryDockView);
            Assert.Equal(411, live.BooruGalleryDockHeight);
            Assert.Equal(open, Config.LoadConfig(profile.Path).BooruGalleryDockOpen);

            // An explicit change of the boxes still takes effect (the save made the new state their baseline).
            editor.BooruGalleryDockHeight = 500;
            editor.BooruGalleryDockOpen = !open;
            editor.BooruGalleryDockViewIndex = 0;
            Save(editor);
            Assert.Equal(500, live.BooruGalleryDockHeight);
            Assert.Equal(!open, live.BooruGalleryDockOpen);
            Assert.Equal(BooruGalleryDockView.Tiles, live.BooruGalleryDockView);
        }
        finally { editor.EndLifetime(); }
    });
}
