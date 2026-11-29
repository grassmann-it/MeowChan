using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;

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
            const BindingFlags properties = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            PropertyInfo setting = typeof(Config).GetProperty(name, properties)!;
            Config config = new();
            Assert.Equal(defaultValue, setting.GetValue(config));
            setting.SetValue(config, maximum);
            config.SaveConfig(profile.Path);
            Config loaded = Config.LoadConfig(profile.Path);
            Assert.Equal(maximum, setting.GetValue(loaded));
            Assert.Equal(maximum, setting.GetValue(loaded.Clone()));
            Config copy = new();
            copy.CopySettingsFieldsFrom(SettingsTransfer.Export(loaded).Deserialize(ConfigJsonContext.Default.Config)!);
            Assert.Equal(maximum, setting.GetValue(copy));

            using SettingsEditor editor = new(loaded);
            SettingsNumberInput input = editor.FindControl<SettingsNumberInput>(name + "Input")!;
            Assert.Equal(name + "Input", AutomationProperties.GetAutomationId(input));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
            Assert.Equal(minimum, input.Minimum);
            Assert.Equal(maximum, input.Maximum);
            Assert.Equal(maximum, input.Value);
            var reset = Assert.Single(editor.ComposeRowMenu(input)!.ToModel().Entries, entry => entry.CommandId == "settings.reset-default");
            Assert.True(reset.Available);
            reset.Invoke!();
            Assert.Equal(defaultValue, input.Value);

            PropertyInfo draft = typeof(SettingsEditor).GetProperty(name, properties)!;
            draft.SetValue(editor, (decimal)minimum);
            input.Value = minimum;
            editor.ResetDraft(readingMedia ? SettingsEditor.SettingsResetScope.ReadingMedia : SettingsEditor.SettingsResetScope.WorkerBudgets);
            Assert.Equal(defaultValue, input.Value);
            Assert.Equal((decimal)defaultValue, draft.GetValue(editor));
        });
}
