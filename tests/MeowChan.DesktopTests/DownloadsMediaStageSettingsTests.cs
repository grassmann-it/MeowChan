using System.IO;
using System.Text.Json;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DownloadsMediaStageSettingsTests
{
    [Theory]
    [InlineData(false, Config.InspectorStageRightMinimumWidth, Config.InspectorStageRightMinimumHeight)]
    [InlineData(true, Config.InspectorStageBottomMinimumWidth, Config.InspectorStageBottomMinimumHeight)]
    public void StageFitsOnlyWhenPlacementMeetsMinimumRoomForStageAndGrid(bool bottom, double minWidth, double minHeight)
    {
        Assert.False(MainWindow.InspectorStageFits(bottom, minWidth, minHeight - 0.1));
        Assert.False(MainWindow.InspectorStageFits(bottom, minWidth - 0.1, minHeight));
        Assert.True(MainWindow.InspectorStageFits(bottom, minWidth, minHeight));
        Assert.True(MainWindow.InspectorStageFits(bottom: false, Config.DownloadsInspectorDockWidthMinimum, Config.InspectorStageRightMinimumHeight));
    }

    [Fact]
    public void StageSharesClampAndRoundTripPerPlacementWhileExcludedFromPortableExports()
    {
        Config defaults = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal(Config.InspectorStageRightPercentDefault, defaults.InspectorStagePercent(bottom: false));
        Assert.Equal(Config.InspectorStageBottomPercentDefault, defaults.InspectorStagePercent(bottom: true));

        Config config = new()
        {
            InspectorStageRightPercent = 1,
            InspectorStageBottomPercent = int.MaxValue
        };
        Assert.Equal(Config.InspectorStagePercentMinimum, config.InspectorStageRightPercent);
        Assert.Equal(Config.InspectorStagePercentMaximum, config.InspectorStageBottomPercent);

        config.SetInspectorStagePercent(bottom: false, 62);
        config.SetInspectorStagePercent(bottom: true, 34);
        Config clone = config.Clone();
        Config copied = new();
        copied.CopyFrom(clone);
        Assert.Equal(62, copied.InspectorStageRightPercent);
        Assert.Equal(34, copied.InspectorStageBottomPercent);

        Config restored = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(clone, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Assert.Equal(62, restored.InspectorStageRightPercent);
        Assert.Equal(34, restored.InspectorStageBottomPercent);

        var portable = SettingsTransfer.Export(clone, "1.2.0");
        Assert.Null(portable[nameof(Config.InspectorStageRightPercent)]);
        Assert.Null(portable[nameof(Config.InspectorStageBottomPercent)]);
    }

    [Fact]
    public void LegacyStageModeAndHeightKeysAreTolerantlyIgnoredOnLoadAndImport()
    {
        const string legacyJson = """
            {
                "SchemaVersion": 1,
                "DownloadsInspectorDockWidth": 460,
                "InspectorPreferGridRight": false,
                "InspectorPreferGridBottom": false,
                "InspectorStageRightHeight": 500,
                "InspectorStageBottomHeight": 300
            }
            """;

        using TempDirectory profile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), legacyJson);
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(460, loaded.DownloadsInspectorDockWidth);
        Assert.Equal(Config.InspectorStageRightPercentDefault, loaded.InspectorStageRightPercent);
        Assert.Equal(Config.InspectorStageBottomPercentDefault, loaded.InspectorStageBottomPercent);

        SettingsImportResult imported = SettingsTransfer.TryImport(legacyJson);
        Assert.True(imported.IsSuccess);
        Assert.Equal(460, Assert.IsType<Config>(imported.Settings).DownloadsInspectorDockWidth);
    }
}
