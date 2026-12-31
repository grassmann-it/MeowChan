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
    [Fact]
    public void ShellQuickSaveUpdatesUntouchedDockFieldsAndPersistsWithoutCommittingTheOpenDraft() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            QuickSettingsHost quick = Assert.IsType<QuickSettingsHost>(shell.ArchivePage.QuickSettingsHost);
            shell.FindControl<Button>("SettingsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContentControl page = shell.FindControl<ContentControl>("SettingsPageHost")!;
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.CommitRender(shell);
                return page is { IsEffectivelyVisible: true, Content: SettingsEditor { IsAvailable: true } };
            }, "the shell's settings editor");
            SettingsEditor editor = Assert.IsType<SettingsEditor>(page.Content);
            bool open = !host.Config.BooruGalleryDockOpen;
            editor.BooruGalleryDockHeight = 500;
            await quick.SaveAsync(config =>
            {
                config.BooruGalleryDockOpen = open;
                config.BooruGalleryDockView = BooruGalleryDockView.List;
                config.BooruGalleryDockHeight = 411;
            });
            await host.FlushPreferencesAsync();
            Config saved = Config.LoadConfig(host.ProfileDirectory);
            Assert.Equal(open, saved.BooruGalleryDockOpen);
            Assert.Equal(BooruGalleryDockView.List, saved.BooruGalleryDockView);
            Assert.Equal(411, saved.BooruGalleryDockHeight);
            Assert.Equal(open, editor.BooruGalleryDockOpen);
            Assert.Equal(1, editor.BooruGalleryDockViewIndex);
            Assert.Equal(500, editor.BooruGalleryDockHeight);
            Assert.True(editor.HasUnsavedChanges);
            editor.CancelChanges();
        });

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

    // The open page shows the bar's new state, and a reset to the default or an explicit "as shown" then differs from its baseline.
    [Fact]
    public void AnOpenSettingsPageFollowsTheBarAndAResetToTheDefaultTakesEffect() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var profile = new TempDirectory();
        Config live = new() { DownloadPath = Path.Combine(profile.Path, "media") };
        var editor = new SettingsEditor(live, draft =>
        {
            Config merged = live.Clone();
            merged.CopySettingsFieldsFrom(draft);
            merged.SaveConfig(profile.Path);
            return Task.CompletedTask;
        }) { IsAvailable = true };
        try
        {
            Assert.Equal(Config.BooruGalleryDockHeightDefault, live.BooruGalleryDockHeight); // the loaded value is the default
            live.BooruGalleryDockHeight = 411;
            live.BooruGalleryDockView = BooruGalleryDockView.List;
            bool open = live.BooruGalleryDockOpen = !live.BooruGalleryDockOpen;
            editor.RefreshConfirmedBooruGalleryDock();
            Assert.Equal(411, editor.BooruGalleryDockHeight);
            Assert.Equal(1, editor.BooruGalleryDockViewIndex);
            Assert.Equal(open, editor.BooruGalleryDockOpen);

            // What "reset to default" leaves in the boxes: the default is no longer the baseline, so the save takes it over.
            editor.BooruGalleryDockHeight = Config.BooruGalleryDockHeightDefault;
            editor.BooruGalleryDockViewIndex = 0;
            Save(editor);
            Assert.Equal(Config.BooruGalleryDockHeightDefault, live.BooruGalleryDockHeight);
            Assert.Equal(BooruGalleryDockView.Tiles, live.BooruGalleryDockView);

            // A changed box is an unsaved draft: the bar's next change does not discard it.
            editor.BooruGalleryDockHeight = 333;
            live.BooruGalleryDockHeight = 420;
            editor.RefreshConfirmedBooruGalleryDock();
            Assert.Equal(333, editor.BooruGalleryDockHeight);
        }
        finally { editor.EndLifetime(); }
    });
}
