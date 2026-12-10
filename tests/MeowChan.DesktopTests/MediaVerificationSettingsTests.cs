using System.Diagnostics;
using System.Reflection;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

public sealed class MediaVerificationSettingsTests
{
    [Fact]
    public async Task ConfigAndQueueDefaultToThreeDaysAndSixtyRechecksPerMinute()
    {
        Config config = new();
        await using DownloadQueue queue = new(1, 1024 * 1024);
        try
        {
            Assert.Equal(72, config.CompletedMediaVerificationHours);
            Assert.Equal(72, queue.CompletedMediaVerificationHours);
            Assert.Equal(60, config.CompletedMediaVerificationsPerMinute);
            Assert.Equal(60, queue.CompletedMediaVerificationsPerMinute);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public void InactiveMediaChecksDefaultToOnForNewAndLegacyProfiles()
    {
        using TempDirectory profile = new();
        string settings = Path.Combine(profile.Path, "settings.json");
        File.WriteAllText(settings, "{}");

        Assert.True(new Config().CheckInactiveMediaOnlyOnChange);
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.True(loaded.CheckInactiveMediaOnlyOnChange);
        Assert.Equal("{}", File.ReadAllText(settings));
    }

    private static async Task<TimeSpan> WaitPhaseAsync(Task task, TimeSpan timeout, string phase, Func<string> describe)
    {
        Stopwatch sw = Stopwatch.StartNew();
        try { await task.WaitAsync(timeout); return sw.Elapsed; }
        catch (TimeoutException error)
        {
            throw new TimeoutException($"Timed out after {sw.Elapsed.TotalMilliseconds:F0} ms (budget {timeout.TotalSeconds:F0} s) in {phase}: {describe()}", error);
        }
    }

    [Fact]
    public async Task HostRestoresOptOutAtStartupAndAppliesBothChoicesWithoutRestart()
    {
        using TempDirectory profile = new();
        new Config
        {
            AutomaticUpdateChecks = false, SaveUrlsOnExit = false,
            DownloadPath = Path.Combine(profile.Path, "media"), CheckInactiveMediaOnlyOnChange = false
        }.SaveConfig(profile.Path);
        TimeSpan timeout = TimeSpan.FromSeconds(15);
        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
        FieldInfo field = typeof(DesktopSessionHost).GetField("_downloadQueue", BindingFlags.Instance | BindingFlags.NonPublic)!;
        DownloadQueue queue = Assert.IsType<DownloadQueue>(field.GetValue(host));
        Assert.False(queue.CheckInactiveMediaOnlyOnChange);
        TimeSpan startElapsed = default, applyTrueElapsed = default, applyFalseElapsed = default;
        string Describe() =>
            $"phases(start={startElapsed.TotalMilliseconds:F0}ms, applyTrue={applyTrueElapsed.TotalMilliseconds:F0}ms, applyFalse={applyFalseElapsed.TotalMilliseconds:F0}ms), "
            + host.DescribeFinalWriteFlushState();

        startElapsed = await WaitPhaseAsync(host.StartAsync(), timeout, "start", Describe);

        foreach (bool enabled in new[] { true, false })
        {
            Config draft = host.Config.Clone();
            draft.CheckInactiveMediaOnlyOnChange = enabled;
            TimeSpan elapsed = await WaitPhaseAsync(host.ApplySettingsAsync(draft), timeout,
                enabled ? "apply-settings(true)" : "apply-settings(false)", Describe);
            if (enabled) applyTrueElapsed = elapsed; else applyFalseElapsed = elapsed;
            Assert.Equal(enabled, queue.CheckInactiveMediaOnlyOnChange);
            Assert.Equal(enabled, host.Config.CheckInactiveMediaOnlyOnChange);
            Assert.Equal(enabled, Config.LoadConfig(profile.Path).CheckInactiveMediaOnlyOnChange);
        }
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
    public void ExportedPreferencesPreserveTheExplicit24HourChoiceCustomRateAndOptOut()
    {
        using TempDirectory profile = new();
        Config config = new() { CompletedMediaVerificationHours = 24, CompletedMediaVerificationsPerMinute = 17, CheckInactiveMediaOnlyOnChange = false };
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), SettingsTransfer.Export(config).ToJsonString());

        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(24, loaded.CompletedMediaVerificationHours);
        Assert.Equal(17, loaded.CompletedMediaVerificationsPerMinute);
        Assert.False(loaded.CheckInactiveMediaOnlyOnChange);
        Assert.False(loaded.Clone().CheckInactiveMediaOnlyOnChange);
        Config applied = new();
        applied.CopySettingsFieldsFrom(loaded);
        Assert.False(applied.CheckInactiveMediaOnlyOnChange);
        Config copied = new();
        copied.CopyFrom(loaded);
        Assert.False(copied.CheckInactiveMediaOnlyOnChange);
    }
}
