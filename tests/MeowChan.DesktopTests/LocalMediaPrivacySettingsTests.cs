using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LocalMediaPrivacySettingsTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"BooruPreviewPrivacy":true}""")]
    public void ExistingProfilesStartOffWithAllAreasSelected(string json) =>
        AssertDefaults(JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!);

    [Fact]
    public void ExistingPortableSettingsKeepTheLocalOptInOff()
    {
        Config portable = Assert.IsType<Config>(SettingsTransfer.TryImport("""{"BooruPreviewPrivacy":true}""").Settings);
        AssertDefaults(portable);
    }

    [Fact]
    public void CloneBothCopyPathsAndBothSerializersPreserveTheSixFields()
    {
        Config source = new()
        {
            LocalMediaPreviewPrivacyEnabled = true,
            LocalMediaPreviewPrivacyDownloads = false,
            LocalMediaPreviewPrivacyArchive = false,
            LocalMediaPreviewPrivacyMedia = false,
            LocalMediaPreviewPrivacyTagging = false,
            LocalMediaPreviewPrivacyFilmstrip = false
        };
        Config clone = source.Clone();
        Config copy = new();
        copy.CopyFrom(clone);
        Config settingsCopy = new() { BooruPreviewPrivacy = true };
        settingsCopy.CopySettingsFieldsFrom(copy);
        Assert.True(settingsCopy.BooruPreviewPrivacy);

        Config serialized = JsonSerializer.Deserialize(JsonSerializer.Serialize(settingsCopy, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Config portable = Assert.IsType<Config>(SettingsTransfer.TryImport(SettingsTransfer.Export(serialized).ToJsonString()).Settings);
        foreach (Config result in new[] { clone, copy, settingsCopy, serialized, portable })
        {
            Assert.True(result.LocalMediaPreviewPrivacyEnabled);
            Assert.False(result.LocalMediaPreviewPrivacyDownloads);
            Assert.False(result.LocalMediaPreviewPrivacyArchive);
            Assert.False(result.LocalMediaPreviewPrivacyMedia);
            Assert.False(result.LocalMediaPreviewPrivacyTagging);
            Assert.False(result.LocalMediaPreviewPrivacyFilmstrip);
        }
    }

    [Fact]
    public void SessionMenuFollowsConfiguredAreasAndPauseResetsOnNextOptIn() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
        {
            using LocalPreviewScope scope = new();
            LocalPreviewPolicy media = scope.For(LocalPreviewArea.Media);
            LocalPreviewPolicy gallery = scope.For(LocalPreviewArea.GalleryFilmstrip);
            LocalPreviewPolicy archive = scope.For(LocalPreviewArea.Archive);
            Grid localRoot = new();
            Grid child = new();
            localRoot.Children.Add(child);
            using IDisposable lease = media.AttachTo(localRoot);
            Config config = new() { BooruPreviewPrivacy = true, LocalMediaPreviewPrivacyArchive = false };
            scope.Apply(config);
            Assert.Null(media.CreateSessionMenuItem());
            Assert.Null(LocalPreviewPolicy.Get(child));

            config.LocalMediaPreviewPrivacyEnabled = true;
            scope.Apply(config);
            Assert.Same(media, LocalPreviewPolicy.Get(child));
            Assert.True(Assert.IsType<MenuItem>(media.CreateSessionMenuItem()).IsChecked);
            Assert.Null(archive.CreateSessionMenuItem());
            scope.ToggleSession(LocalPreviewArea.GalleryFilmstrip);
            Assert.Null(LocalPreviewPolicy.Get(child));
            Assert.False(Assert.IsType<MenuItem>(media.CreateSessionMenuItem()).IsChecked);
            Assert.False(Assert.IsType<MenuItem>(gallery.CreateSessionMenuItem()).IsChecked);
            Assert.True(config.LocalMediaPreviewPrivacyEnabled);
            config.LocalMediaPreviewPrivacyEnabled = false;
            scope.Apply(config);
            Assert.Null(gallery.CreateSessionMenuItem());
            config.LocalMediaPreviewPrivacyEnabled = true;
            scope.Apply(config);
            Assert.True(gallery.IsActive);
            Assert.Same(media, LocalPreviewPolicy.Get(child));
        });

    [Fact]
    public void DraftDiscardLanguageChangeApplyAndReadingMediaResetHaveDistinctEffects() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
        {
            string language = Texts.Language;
            Config config = new() { BooruPreviewPrivacy = true };
            using LocalPreviewScope scope = new();
            LocalPreviewPolicy media = scope.For(LocalPreviewArea.Media);
            LocalPreviewPolicy archive = scope.For(LocalPreviewArea.Archive);
            using SettingsEditor editor = new(config, candidate =>
            {
                scope.Apply(candidate);
                return Task.CompletedTask;
            }) { IsAvailable = true };
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            try
            {
                editor.LocalMediaPreviewPrivacyEnabled = true;
                editor.LocalMediaPreviewPrivacyArchive = false;
                Texts.SetLanguage("de");
                Assert.Equal("Lokale Medienvorschauen verwischen", editor.LocalMediaPreviewPrivacyEnabledLabel);
                Assert.True(editor.LocalMediaPreviewPrivacyEnabled);
                Assert.False(media.IsActive);
                editor.CancelChanges();
                Assert.False(editor.LocalMediaPreviewPrivacyEnabled);
                Assert.True(editor.LocalMediaPreviewPrivacyArchive);
                Assert.False(media.IsActive);

                editor.LocalMediaPreviewPrivacyEnabled = true;
                editor.LocalMediaPreviewPrivacyArchive = false;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.WaitUntil(() => media.IsActive && !editor.IsBusy, "local privacy enabled");
                Assert.True(config.LocalMediaPreviewPrivacyEnabled);
                Assert.False(archive.IsActive);

                editor.ResetDraft(SettingsEditor.SettingsResetScope.ReadingMedia);
                Assert.False(editor.LocalMediaPreviewPrivacyEnabled);
                Assert.True(editor.LocalMediaPreviewPrivacyArchive);
                Assert.True(media.IsActive);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.WaitUntil(() => !media.IsActive && !editor.IsBusy, "local privacy reset applied");
                AssertDefaults(config);
                Assert.True(config.BooruPreviewPrivacy);
            }
            finally { Texts.SetLanguage(language); }
        });

    [Fact]
    public void SearchOpensTheAreaGroupAndTheRowMenuResetsItsOwnChoice() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
        {
            using SettingsEditor editor = new(new Config()) { IsAvailable = true };
            editor.FindControl<SearchBox>("SettingsSearchBox")!.Debounce = TimeSpan.Zero;
            editor.LocalMediaPreviewPrivacyEnabled = true;
            editor.LocalMediaPreviewPrivacyFilmstrip = false;
            var hit = editor.ProbeSearchJump(editor.LocalMediaPreviewPrivacyFilmstripLabel);
            Assert.NotNull(hit);
            Assert.Equal(editor.LocalMediaPreviewPrivacyFilmstripLabel, hit.Value.Label);
            Assert.True(hit.Value.AllOpen);
            Control input = editor.FindControl<Control>("LocalMediaPreviewPrivacyFilmstripInput")!;
            ContextMenuEntry reset = Assert.Single(editor.ComposeRowMenu(input)!.ToModel().Entries,
                entry => entry.CommandId == SettingsRowMenu.Reset);
            Assert.True(reset.Available);
            reset.Invoke!();
            Assert.True(editor.LocalMediaPreviewPrivacyFilmstrip);
            Assert.True(editor.LocalMediaPreviewPrivacyEnabled);
        });

    private static void AssertDefaults(Config config)
    {
        Assert.False(config.LocalMediaPreviewPrivacyEnabled);
        Assert.True(config.LocalMediaPreviewPrivacyDownloads);
        Assert.True(config.LocalMediaPreviewPrivacyArchive);
        Assert.True(config.LocalMediaPreviewPrivacyMedia);
        Assert.True(config.LocalMediaPreviewPrivacyTagging);
        Assert.True(config.LocalMediaPreviewPrivacyFilmstrip);
    }
}
