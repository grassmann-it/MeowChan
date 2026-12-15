using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruWatcherIntervalSettingsTests
{
    [Fact]
    public void SettingShowsBoundsAndResetsToDefaultWithoutChangingExportedValue() => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Config config = new() { BooruWatcherIntervalMinutes = 360 };
        var editor = new SettingsEditor(config);
        try
        {
            Assert.True(editor.RevealSetting(nameof(Config.BooruWatcherIntervalMinutes)));
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                item => AutomationProperties.GetAutomationId(item) == "BooruWatcherIntervalMinutesInput");
            Assert.Equal((360m, 60m, 10080m), (input.Value, input.Minimum, input.Maximum));
            editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsBackgroundPolicy);
            Assert.Equal(60m, input.Value);
            Config restored = JsonSerializer.Deserialize(SettingsTransfer.Export(config, "1.2.0").ToJsonString(),
                ConfigJsonContext.Default.Config)!;
            Assert.Equal(360, restored.BooruWatcherIntervalMinutes);
        }
        finally { editor.EndLifetime(); }
    });

    [Theory]
    [InlineData(59, 60)]
    [InlineData(10081, 10080)]
    public void InvalidIntervalsAreRejectedOnSaveAndClampedWhenLoaded(int minutes, int expected)
    {
        Config invalid = new() { BooruWatcherIntervalMinutes = minutes };
        Assert.Equal(nameof(Config.BooruWatcherIntervalMinutes),
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.Validate()).ParamName);
        string json = JsonSerializer.Serialize(new { BooruWatcherIntervalMinutes = minutes });
        Config loaded = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(expected, loaded.BooruWatcherIntervalMinutes);
        loaded.Validate();
    }
}
