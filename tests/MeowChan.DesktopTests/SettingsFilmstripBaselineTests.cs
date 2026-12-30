using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

// E1: the filmstrip box is also changed directly (Shift+L in the gallery) while an already built Settings page keeps its draft. A save of something
// else must not roll that back, an explicit tick must still take effect, and a box the person changed but has not saved is not thrown away.
[Collection("Avalonia global state")]
public sealed class SettingsFilmstripBaselineTests
{
    private static readonly GalleryLayoutChoice FilmstripOn = new(Filmstrip: true);

    private static void Save(SettingsEditor editor)
    {
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the settings save"));
        Assert.False(editor.HasError, editor.ErrorMessage);
    }

    [Fact]
    public void FilmstripUnrelatedSaveChangesNothingAndTheExplicitTickTakesEffect() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var profile = new TempDirectory();
        Config live = new() { DownloadPath = Path.Combine(profile.Path, "media") };
        new GalleryLayoutPreferences(FilmstripOn, FilmstripOn).ApplyTo(live);
        var editor = new SettingsEditor(live, candidate => { candidate.SaveConfig(profile.Path); return Task.CompletedTask; }) { IsAvailable = true };
        try
        {
            // Shift+L in the gallery turns the View strip off; the Tagging strip stays on.
            new GalleryLayoutPreferences(FilmstripOn with { Filmstrip = false }, FilmstripOn).ApplyTo(live);
            editor.RefreshConfirmedGalleryFilmstrip(false);
            Assert.False(editor.GalleryFilmstrip);

            editor.ControlsIdleHideMs = (editor.ControlsIdleHideMs ?? 3000) + 500;
            Save(editor);
            GalleryLayoutPreferences after = GalleryLayoutPreferences.FromConfig(live);
            Assert.False(after.View.Filmstrip);
            Assert.NotEqual(false, after.Tag.Filmstrip); // untouched: the unrelated save did not switch the Tagging strip off

            // The explicit tick afterwards differs from the box's baseline and turns the strip on in both modes.
            editor.GalleryFilmstrip = true;
            Save(editor);
            after = GalleryLayoutPreferences.FromConfig(live);
            Assert.NotEqual(false, after.View.Filmstrip);
            Assert.NotEqual(false, after.Tag.Filmstrip);
            Assert.True(live.GalleryFilmstrip);
        }
        finally { editor.EndLifetime(); }
    });

    [Fact]
    public void FilmstripAnUnsavedBoxChangeIsNotDiscardedByTheGallery() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var profile = new TempDirectory();
        Config live = new() { DownloadPath = Path.Combine(profile.Path, "media") };
        new GalleryLayoutPreferences(FilmstripOn, FilmstripOn).ApplyTo(live);
        var editor = new SettingsEditor(live, candidate => { candidate.SaveConfig(profile.Path); return Task.CompletedTask; }) { IsAvailable = true };
        try
        {
            editor.GalleryFilmstrip = false; // the person unticked the box and has not saved yet
            new GalleryLayoutPreferences(FilmstripOn, FilmstripOn with { Filmstrip = false }).ApplyTo(live);
            editor.RefreshConfirmedGalleryFilmstrip(true); // the gallery changed its own layout meanwhile
            Assert.False(editor.GalleryFilmstrip);
            Save(editor);
            GalleryLayoutPreferences after = GalleryLayoutPreferences.FromConfig(live);
            Assert.False(after.View.Filmstrip);
            Assert.False(after.Tag.Filmstrip);
        }
        finally { editor.EndLifetime(); }
    });
}
