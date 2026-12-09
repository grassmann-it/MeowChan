using System.Text.Json;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DownloadsMediaStageSettingsTests
{
    [Theory]
    [InlineData(false, 420)]
    [InlineData(true, 240)]
    public void GridIsTheDefaultAndAnOptInStageStartsAtThePlacementThreshold(bool bottom, int threshold)
    {
        Config config = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.True(config.InspectorPrefersGrid(bottom));
        Assert.False(MainWindow.InspectorUsesStage(config, bottom, threshold));
        config.SetInspectorGridPreference(bottom, false);
        Assert.False(MainWindow.InspectorUsesStage(config, bottom, threshold - 0.1));
        Assert.True(MainWindow.InspectorUsesStage(config, bottom, threshold));
        Assert.False(MainWindow.InspectorUsesStage(config, !bottom, 420));
        config.SetInspectorGridPreference(bottom, true);
        Assert.False(MainWindow.InspectorUsesStage(config, bottom, threshold));
    }

    [Theory]
    [InlineData("""{"InspectorPreferGridRight":false}""", false)]
    [InlineData("""{"InspectorPreferGridBottom":false}""", true)]
    public void StoredStageChoiceSurvivesWhileAnOmittedPreferenceDefaultsToGrid(string json, bool bottom)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.False(config.InspectorPrefersGrid(bottom));
        Assert.True(config.InspectorPrefersGrid(!bottom));
        Assert.True(MainWindow.InspectorUsesStage(config, bottom, config.InspectorStageMinimumHeight(bottom)));
    }

    [Fact]
    public void ThresholdsClampAndRoundTripWhileLayoutChoiceStaysInTheProfile()
    {
        Config config = new() { InspectorStageRightHeight = 1, InspectorStageBottomHeight = int.MaxValue };
        Assert.Equal(Config.InspectorStageRightHeightMinimum, config.InspectorStageRightHeight);
        Assert.Equal(Config.InspectorStageBottomHeightMaximum, config.InspectorStageBottomHeight);
        config.SetInspectorGridPreference(bottom: true, grid: true);
        config.SetInspectorGridPreference(bottom: false, grid: false);

        Config clone = config.Clone();
        Config restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(clone, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Assert.True(restored.InspectorPreferGridBottom);
        Assert.False(restored.InspectorPreferGridRight);
        var portable = SettingsTransfer.Export(clone, "1.2.0");
        Assert.Null(portable[nameof(Config.InspectorPreferGridBottom)]);
        Assert.Null(portable[nameof(Config.InspectorPreferGridRight)]);
        Config imported = portable.Deserialize(ConfigJsonContext.Default.Config)!;
        Assert.Equal(config.InspectorStageRightHeight, imported.InspectorStageRightHeight);
        Assert.Equal(config.InspectorStageBottomHeight, imported.InspectorStageBottomHeight);
    }
}
