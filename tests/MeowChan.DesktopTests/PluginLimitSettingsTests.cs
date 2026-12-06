using System.Runtime.CompilerServices;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Contracts;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PluginLimitSettingsTests
{
    private static readonly string[] Keys =
    [
        "budgets.pluginConsecutiveFailedStarts", "budgets.pluginConsecutiveFailedStartsHint",
        "budgets.pluginExitDrainGraceSeconds", "budgets.pluginExitDrainGraceSecondsHint",
    ];

    [Fact]
    public void DefaultsMatchTheRuntimeDefaults()
    {
        Config config = new();
        Assert.Equal(3, config.PluginConsecutiveFailedStartLimit);
        Assert.Equal(2, config.PluginExitDrainGraceSeconds);
    }

    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(99, 10, 99, 30)]
    [InlineData(5, 5, 7, 7)]
    public void ClampedKeepsBothValuesInRange(int failed, int expectedFailed, int seconds, int expectedSeconds)
    {
        Config.PluginLimitOptions clamped = new Config.PluginLimitOptions(failed, seconds).Clamped();
        Assert.Equal(expectedFailed, clamped.ConsecutiveFailedStartLimit);
        Assert.Equal(expectedSeconds, clamped.ExitDrainGraceSeconds);
    }

    [Fact]
    public void DeserializationClampsOutOfRangeValues()
    {
        Config loaded = JsonSerializer.Deserialize<Config>("{\"PluginConsecutiveFailedStartLimit\":500,\"PluginExitDrainGraceSeconds\":-4}")!;
        Assert.Equal(PluginWorkerOptions.ConsecutiveFailedStartsMaximum, loaded.PluginConsecutiveFailedStartLimit);
        Assert.Equal(PluginWorkerOptions.ExitDrainGraceSecondsMinimum, loaded.PluginExitDrainGraceSeconds);
    }

    [Fact]
    public void ValidateRejectsOutOfRangeValues()
    {
        new Config().Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { PluginConsecutiveFailedStartLimit = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { PluginExitDrainGraceSeconds = 31 }.Validate());
    }

    [Fact]
    public void CloneCopyAndPortableSnapshotCarryBothValues()
    {
        Config source = new() { PluginConsecutiveFailedStartLimit = 6, PluginExitDrainGraceSeconds = 9 };
        Config clone = source.Clone();
        Assert.Equal((6, 9), (clone.PluginConsecutiveFailedStartLimit, clone.PluginExitDrainGraceSeconds));

        Config copy = new();
        copy.CopyFrom(source);
        Assert.Equal((6, 9), (copy.PluginConsecutiveFailedStartLimit, copy.PluginExitDrainGraceSeconds));

        Config settings = new();
        settings.CopySettingsFieldsFrom(source);
        Assert.Equal((6, 9), (settings.PluginConsecutiveFailedStartLimit, settings.PluginExitDrainGraceSeconds));

        Config portable = SettingsTransfer.CreatePortableSnapshot(source);
        Assert.Equal((6, 9), (portable.PluginConsecutiveFailedStartLimit, portable.PluginExitDrainGraceSeconds));
    }

    [Fact]
    public void RuntimeAndSessionUseTheConfiguredValuesInsteadOfLiterals()
    {
        string client = Read("MeowChan.PluginHost/Runtime/PluginWorkerClient.cs");
        Assert.DoesNotContain("const int MaximumConsecutiveFailedStarts", client);
        Assert.Contains("_options.MaximumConsecutiveFailedStarts", client);
        string connection = Read("MeowChan.PluginHost/Runtime/WorkerConnection.cs");
        Assert.Contains("reader.WaitAsync(TimeSpan.FromSeconds(options.ExitDrainGraceSeconds)", connection);
        Assert.DoesNotContain("_reader.WaitAsync(TimeSpan.FromSeconds(2)", connection);
        string session = Read("Desktop/PluginSession.cs");
        Assert.Contains("MaximumConsecutiveFailedStarts = pluginLimits.ConsecutiveFailedStartLimit", session);
        Assert.Contains("ExitDrainGraceSeconds = pluginLimits.ExitDrainGraceSeconds", session);
        string editor = Read("Desktop/Views/Settings/SettingsEditor.Limits.cs");
        Assert.Contains("nameof(Config.PluginConsecutiveFailedStartLimit)", editor);
        Assert.Contains("nameof(Config.PluginExitDrainGraceSeconds)", editor);
    }

    [Fact]
    public void BuiltInCatalogsDefineTheTexts()
    {
        foreach (string key in Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]), key);
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]), key);
        }
        Assert.Contains("{0}", BuiltInCatalog.English["budgets.pluginConsecutiveFailedStartsHint"]);
        Assert.Contains("{2}", BuiltInCatalog.German["budgets.pluginExitDrainGraceSecondsHint"]);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryBundledPackTranslatesTheTexts(string code)
    {
        using Stream? stream = Texts.OpenBundledPack(code);
        Assert.NotNull(stream);
        using JsonDocument pack = JsonDocument.Parse(stream);
        JsonElement strings = pack.RootElement.GetProperty("strings");
        foreach (string key in Keys)
        {
            string text = strings.GetProperty(key).GetString()!;
            Assert.NotEqual(BuiltInCatalog.English[key], text);
            if (key.EndsWith("Hint", StringComparison.Ordinal))
                foreach (string placeholder in new[] { "{0}", "{1}", "{2}" }) Assert.Contains(placeholder, text);
        }
    }

    private static string Read(string relative, [CallerFilePath] string path = "") =>
        File.ReadAllText(Path.Combine(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..")), relative));
}
