using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReviewLimitSettingsTests
{
    [Theory]
    [InlineData("BooruLocalTagSuggestionCount", 12, 0, 50, true)]
    [InlineData("MediaSidebarInfoMaximumShare", 40, 20, 60, true)]
    [InlineData("TagSuggestionConfidencePercent", 35, 5, 95, false)]
    [InlineData("TagSuggestionStoreMiB", 32, 4, 256, false)]
    public void LimitsSurviveSaveAndTransferAndResetFromTheirRowAndSection(string name, int defaultValue, int minimum, int maximum, bool readingMedia)
        => BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using TempDirectory importProfile = new();
            const BindingFlags properties = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            PropertyInfo setting = typeof(Config).GetProperty(name, properties)!;
            PropertyInfo draft = typeof(SettingsEditor).GetProperty(name, properties)!;
            string inputName = name + "Input";
            string settingsPath = Path.Combine(profile.Path, "settings.json");
            string importPath = Path.Combine(importProfile.Path, "settings.json");
            JsonObject oldSettings = new() { [nameof(Config.SchemaVersion)] = 1, [nameof(Config.DownloadPath)] = profile.Path };
            File.WriteAllText(settingsPath, oldSettings.ToJsonString());

            Config config = Config.LoadConfig(profile.Path);
            Assert.Equal(SettingsLoadProblem.None, config.LoadProblem);
            Assert.Equal(defaultValue, setting.GetValue(new Config()));
            Assert.Equal(defaultValue, setting.GetValue(config));

            // Only the standalone editor needs the opt-in to expose the Tagger row menu.
            using IDisposable features = DesktopFeatureFlags.OverrideForTests(marketplace: false, localTagger: !readingMedia);
            using SettingsEditor editor = new(config);
            SettingsNumberInput input = Assert.IsType<SettingsNumberInput>(editor.FindControl<SettingsNumberInput>(inputName));
            Assert.Equal(inputName, AutomationProperties.GetAutomationId(input));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
            Assert.Equal(minimum, input.Minimum);
            Assert.Equal(maximum, input.Maximum);
            Assert.Equal(defaultValue, input.Value);
            input.Value = maximum;
            input.Text = maximum.ToString(CultureInfo.CurrentCulture);
            Save(editor);

            Config loaded = Config.LoadConfig(profile.Path);
            Assert.Equal(maximum, setting.GetValue(loaded));
            Assert.Equal(maximum, setting.GetValue(loaded.Clone()));
            using (SettingsEditor reopened = new(loaded))
            {
                SettingsNumberInput reopenedInput = Assert.IsType<SettingsNumberInput>(reopened.FindControl<SettingsNumberInput>(inputName));
                Assert.Equal(maximum, reopenedInput.Value);
                Assert.Equal(maximum.ToString(CultureInfo.CurrentCulture), reopenedInput.Text);
            }
            ContextMenuBuilder? menu = editor.ComposeRowMenu(input);
            Assert.NotNull(menu);
            ContextMenuEntry reset = Assert.Single(menu.ToModel().Entries, entry => entry.CommandId == "settings.reset-default");
            Assert.True(reset.Available);
            reset.Invoke!();
            Assert.Equal(defaultValue, input.Value);

            draft.SetValue(editor, (decimal)minimum);
            input.Value = minimum;
            editor.ResetDraft(readingMedia ? SettingsEditor.SettingsResetScope.ReadingMedia : SettingsEditor.SettingsResetScope.WorkerBudgets);
            Assert.Equal(defaultValue, input.Value);
            Assert.Equal((decimal)defaultValue, draft.GetValue(editor));
            Assert.Equal(maximum, setting.GetValue(Config.LoadConfig(profile.Path)));

            // Export while the reset is still a draft, then load the exported bytes as a separate profile.
            File.WriteAllBytes(importPath, SettingsExportUiTests.ExportSavedSettingsToMemory(editor));
            Config imported = Config.LoadConfig(importProfile.Path);
            Assert.Equal(SettingsLoadProblem.None, imported.LoadProblem);
            Assert.Equal(maximum, setting.GetValue(imported));
            Config copy = new();
            copy.CopySettingsFieldsFrom(imported);
            Assert.Equal(maximum, setting.GetValue(copy));

            if (!readingMedia)
            {
                using IDisposable disabled = DesktopFeatureFlags.OverrideForTests(marketplace: false, localTagger: false);
                using SettingsEditor hiddenEditor = new(imported);
                Assert.False(hiddenEditor.FindControl<Control>("SettingsLocalTaggerLimits")!.IsVisible);
                SettingsNumberInput hiddenInput = Assert.IsType<SettingsNumberInput>(hiddenEditor.FindControl<SettingsNumberInput>(inputName));
                Assert.Null(hiddenEditor.ComposeRowMenu(hiddenInput));
                bool saveUrlsOnExit = !imported.SaveUrlsOnExit;
                hiddenEditor.SaveUrlsOnExit = saveUrlsOnExit;
                Save(hiddenEditor);
                Config resaved = Config.LoadConfig(importProfile.Path);
                Assert.Equal(saveUrlsOnExit, resaved.SaveUrlsOnExit);
                Assert.Equal(maximum, setting.GetValue(resaved));
            }

            Save(editor);
            Config resetConfig = Config.LoadConfig(profile.Path);
            Assert.Equal(SettingsLoadProblem.None, resetConfig.LoadProblem);
            Assert.Equal(defaultValue, setting.GetValue(resetConfig));
        });

    private static void Save(SettingsEditor editor)
    {
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => !editor.IsBusy, "settings save");
        Assert.False(editor.HasError, editor.ErrorDetails ?? editor.ErrorMessage);
    }
}
