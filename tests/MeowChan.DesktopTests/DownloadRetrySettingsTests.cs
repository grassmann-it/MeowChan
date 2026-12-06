using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DownloadRetrySettingsTests
{
    [Fact]
    public void LegacyDefaultsAndEditedValuesSurviveSettingsCopiesAndPortableExport()
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), "{}");
        Config original = Config.LoadConfig(directory.Path);
        Assert.Null(original.LoadWarning);
        Assert.Equal((3, 1, 5), Values(original));

        original.DownloadAttemptsPerFile = 10;
        original.DownloadFirstRetryMinutes = 2;
        original.DownloadLaterRetryMinutes = 15;
        Config live = new();
        live.CopySettingsFieldsFrom(original.Clone());
        Config copy = new();
        copy.CopyFrom(live);
        copy.SaveConfig(directory.Path);

        Config restored = Config.LoadConfig(directory.Path);
        Assert.Null(restored.LoadWarning);
        Assert.Equal((10, 2, 15), Values(restored));
        var exported = SettingsTransfer.Export(restored);
        Assert.Equal(10, exported[nameof(Config.DownloadAttemptsPerFile)]!.GetValue<int>());
        Assert.Equal(2, exported[nameof(Config.DownloadFirstRetryMinutes)]!.GetValue<int>());
        Assert.Equal(15, exported[nameof(Config.DownloadLaterRetryMinutes)]!.GetValue<int>());
    }

    [Theory]
    [InlineData(0, 1, 5, nameof(Config.DownloadAttemptsPerFile))]
    [InlineData(11, 1, 5, nameof(Config.DownloadAttemptsPerFile))]
    [InlineData(3, 0, 5, nameof(Config.DownloadFirstRetryMinutes))]
    [InlineData(3, 1, 1441, nameof(Config.DownloadLaterRetryMinutes))]
    public void ConfigAndSessionOptionsRejectInvalidBounds(int attempts, int first, int later, string parameter)
    {
        Config config = new() { DownloadAttemptsPerFile = attempts, DownloadFirstRetryMinutes = first, DownloadLaterRetryMinutes = later };
        SessionOptions options = new() { DownloadPath = config.CanonicalDownloadPath, DownloadAttemptsPerFile = attempts,
            DownloadFirstRetryMinutes = first, DownloadLaterRetryMinutes = later };
        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(config.Validate).ParamName);
        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(options.Validate).ParamName);
    }

    private static (int, int, int) Values(Config config) =>
        (config.DownloadAttemptsPerFile, config.DownloadFirstRetryMinutes, config.DownloadLaterRetryMinutes);
}
