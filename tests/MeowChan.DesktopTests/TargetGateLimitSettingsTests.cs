using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

public sealed class TargetGateLimitSettingsTests
{
    [Fact]
    public void DefaultsAndBoundsMatchTheFormerHardCodedLimits()
    {
        Config config = new();
        Assert.Equal(60, config.TargetGateRecheckSeconds);
        Assert.Equal(1024, config.TargetGateMaximumTargets);
        Assert.Equal((10, 3600), (Config.TargetGateRecheckSecondsMinimum, Config.TargetGateRecheckSecondsMaximum));
        Assert.Equal((16, 16384), (Config.TargetGateMaximumTargetsMinimum, Config.TargetGateMaximumTargetsMaximum));
    }

    [Fact]
    public void ClampedAndValidateEnforceTheBounds()
    {
        Assert.Equal(new Config.TargetGateLimitOptions(10, 16), new Config.TargetGateLimitOptions(1, 1).Clamped());
        Assert.Equal(new Config.TargetGateLimitOptions(3600, 16384), new Config.TargetGateLimitOptions(99999, 99999).Clamped());
        Config config = new() { DownloadPath = Path.GetTempPath() };
        config.Validate();
        config.TargetGateRecheckSeconds = 9;
        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
        config.TargetGateRecheckSeconds = 10;
        config.TargetGateMaximumTargets = 20000;
        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }

    [Fact]
    public void DeserializationClampsOutOfRangeValues()
    {
        Config config = JsonSerializer.Deserialize("{\"TargetGateRecheckSeconds\":1,\"TargetGateMaximumTargets\":999999}",
            ConfigJsonContext.Default.Config)!;
        Assert.Equal(10, config.TargetGateRecheckSeconds);
        Assert.Equal(16384, config.TargetGateMaximumTargets);
    }

    [Fact]
    public void ValuesSurviveCloneCopyAndPortableTransfer()
    {
        Config source = new() { DownloadPath = Path.GetTempPath(), TargetGateRecheckSeconds = 25, TargetGateMaximumTargets = 77 };
        Config fullCopy = new();
        fullCopy.CopyFrom(source);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(source);
        Config portable = JsonSerializer.Deserialize(SettingsTransfer.Export(source).ToJsonString(), ConfigJsonContext.Default.Config)!;
        foreach (Config copy in new[] { source.Clone(), fullCopy, settingsCopy, portable })
        {
            Assert.Equal(25, copy.TargetGateRecheckSeconds);
            Assert.Equal(77, copy.TargetGateMaximumTargets);
        }
    }

    [Fact]
    public void EnglishAndGermanCatalogsAndAllBundledPacksCarryTheFourTexts()
    {
        string[] keys = ["budgets.targetGateRecheckSeconds", "budgets.targetGateRecheckSecondsHint",
            "budgets.targetGateMaximumTargets", "budgets.targetGateMaximumTargetsHint"];
        foreach (string key in keys)
        {
            Assert.Contains(key, BuiltInCatalog.English.Keys);
            Assert.Contains(key, BuiltInCatalog.German.Keys);
        }
        string root = FindRoot();
        string[] packs = Directory.GetFiles(Path.Combine(root, "Desktop/Localization/Packs"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (string pack in packs)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(pack));
            JsonElement strings = document.RootElement.GetProperty("strings");
            foreach (string key in keys)
                Assert.True(strings.TryGetProperty(key, out JsonElement text) && !string.IsNullOrWhiteSpace(text.GetString()), pack + ": " + key);
        }
    }

    [Fact]
    public void SettingsEditorRegistersBothRows()
    {
        string source = File.ReadAllText(Path.Combine(FindRoot(), "Desktop/Views/Settings/SettingsEditor.Limits.cs"));
        Assert.Contains("nameof(Config.TargetGateRecheckSeconds)", source);
        Assert.Contains("nameof(Config.TargetGateMaximumTargets)", source);
    }

    private static string FindRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Desktop/Config.cs"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
