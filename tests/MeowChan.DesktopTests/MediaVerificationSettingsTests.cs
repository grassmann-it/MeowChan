using MeowChan.Desktop;
using MeowChan.Downloader;

namespace MeowChan.DesktopTests;

public sealed class MediaVerificationSettingsTests
{
    [Fact]
    public async Task ConfigAndQueueDefaultToThreeDaysAndSixtyRechecksPerMinute()
    {
        Config config = new();
        DownloadQueue queue = new(1, 1024 * 1024);
        try
        {
            Assert.Equal(72, config.CompletedMediaVerificationHours);
            Assert.Equal(72, queue.CompletedMediaVerificationHours);
            Assert.Equal(60, config.CompletedMediaVerificationsPerMinute);
            Assert.Equal(60, queue.CompletedMediaVerificationsPerMinute);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Theory]
    [InlineData("{}", 72)]
    [InlineData("""{"CompletedMediaVerificationHours":24}""", 72)]
    [InlineData("""{"PreferenceDefaultsRevision":2,"CompletedMediaVerificationHours":24}""", 72)]
    [InlineData("""{"CompletedMediaVerificationHours":36,"PreferenceDefaultsRevision":2}""", 36)]
    [InlineData("""{"PreferenceDefaultsRevision":3,"CompletedMediaVerificationHours":24}""", 24)]
    public void UpgradeChangesOnlyTheOldDefaultAndAllowsSelecting24Again(string json, int expected)
    {
        using TempDirectory profile = new();
        string settings = Path.Combine(profile.Path, "settings.json");
        File.WriteAllText(settings, json);

        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(expected, loaded.CompletedMediaVerificationHours);
        Assert.Equal(Config.CurrentPreferenceDefaultsRevision, loaded.PreferenceDefaultsRevision);
        Assert.Equal(json, File.ReadAllText(settings));

        loaded.CompletedMediaVerificationHours = 24;
        loaded.SaveConfig();
        Assert.Equal(24, Config.LoadConfig(profile.Path).CompletedMediaVerificationHours);
    }

    [Theory]
    [InlineData("""{"SchemaVersion":1,"PreferenceDefaultsRevision":2,"VideoVolume":31}""", 8, 4096)]
    [InlineData("""{"VideoVolume":31,"WriterManifestCacheMiB":-1,"MediaVerificationHistoryLimit":0}""", 0, 1)]
    [InlineData("""{"VideoVolume":31,"WriterManifestCacheMiB":33,"MediaVerificationHistoryLimit":65537}""", 32, 65536)]
    public void LoadingOlderBudgetsKeepsUserPreferencesAndThePreSaveBackup(string json, int cache, int history)
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, "settings.json");
        File.WriteAllText(path, json);
        Config settings = Config.LoadConfig(profile.Path);
        Assert.Null(settings.LoadWarning);
        Assert.Equal(31, settings.VideoVolume);
        Assert.Equal((72, cache, history), (settings.CompletedMediaVerificationHours, settings.WriterManifestCacheMiB, settings.MediaVerificationHistoryLimit));
        Assert.Equal(json, File.ReadAllText(path));
        settings.SaveConfig();
        Assert.Equal(json, File.ReadAllText(path + ".bak"));
        Config reopened = Config.LoadConfig(profile.Path);
        Assert.Null(reopened.LoadWarning);
        Assert.Equal((cache, history), (reopened.WriterManifestCacheMiB, reopened.MediaVerificationHistoryLimit));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(720, 600)]
    public void ValidateAcceptsBothInclusiveBounds(int hours, int rate)
    {
        Config config = new() { CompletedMediaVerificationHours = hours, CompletedMediaVerificationsPerMinute = rate };
        config.Validate();
    }

    [Theory]
    [InlineData(0, 60, 1, 60, nameof(Config.CompletedMediaVerificationHours))]
    [InlineData(721, 60, 720, 60, nameof(Config.CompletedMediaVerificationHours))]
    [InlineData(72, 0, 72, 1, nameof(Config.CompletedMediaVerificationsPerMinute))]
    [InlineData(72, 601, 72, 600, nameof(Config.CompletedMediaVerificationsPerMinute))]
    public void InvalidDraftsAreRejectedAndStoredNumbersAreClamped(int hours, int rate, int expectedHours, int expectedRate, string field)
    {
        Config candidate = new() { CompletedMediaVerificationHours = hours, CompletedMediaVerificationsPerMinute = rate };
        Assert.Equal(field, Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate).ParamName);

        using TempDirectory profile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"),
            $$"""{"CompletedMediaVerificationHours":{{hours}},"CompletedMediaVerificationsPerMinute":{{rate}} }""");
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(expectedHours, loaded.CompletedMediaVerificationHours);
        Assert.Equal(expectedRate, loaded.CompletedMediaVerificationsPerMinute);
    }

    [Fact]
    public void ExportedPreferencesLoadWithTheExplicit24HourChoiceAndCustomRate()
    {
        using TempDirectory profile = new();
        Config config = new() { CompletedMediaVerificationHours = 24, CompletedMediaVerificationsPerMinute = 17 };
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), SettingsTransfer.Export(config).ToJsonString());

        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(24, loaded.CompletedMediaVerificationHours);
        Assert.Equal(17, loaded.CompletedMediaVerificationsPerMinute);
    }
}
