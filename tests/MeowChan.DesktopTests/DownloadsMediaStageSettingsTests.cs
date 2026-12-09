using System.Text.Json;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DownloadsMediaStageSettingsTests
{
    [Theory]
    [InlineData(false, 420)]
    [InlineData(true, 240)]
    public void StageStartsAtThePlacementThresholdAndHonorsTheRememberedGrid(bool bottom, int threshold)
    {
        Config config = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.False(MainWindow.InspectorUsesStage(config, bottom, threshold - 0.1));
        Assert.True(MainWindow.InspectorUsesStage(config, bottom, threshold));
        config.SetInspectorGridPreference(bottom, true);
        Assert.False(MainWindow.InspectorUsesStage(config, bottom, threshold));
        Assert.True(MainWindow.InspectorUsesStage(config, !bottom, 420));
    }

    [Fact]
    public void ThresholdsClampAndRoundTripWhileLayoutChoiceStaysInTheProfile()
    {
        Config config = new() { InspectorStageRightHeight = 1, InspectorStageBottomHeight = int.MaxValue };
        Assert.Equal(Config.InspectorStageRightHeightMinimum, config.InspectorStageRightHeight);
        Assert.Equal(Config.InspectorStageBottomHeightMaximum, config.InspectorStageBottomHeight);
        config.SetInspectorGridPreference(bottom: true, grid: true);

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
