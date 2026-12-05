using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

public sealed class JournalStartupCacheSettingTests
{
    [Fact]
    public void NewAndOlderSettingsUseTheStoreDefault()
    {
        Assert.Equal(32, WorkStateStore.JournalStartupCacheDefaultMiB);
        Assert.Equal(1, WorkStateStore.JournalStartupCacheMinMiB);
        Assert.Equal(256, WorkStateStore.JournalStartupCacheMaxMiB);
        Assert.Equal(WorkStateStore.JournalStartupCacheDefaultMiB, new Config().JournalStartupCacheMiB);
        Config older = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal(WorkStateStore.JournalStartupCacheDefaultMiB, older.JournalStartupCacheMiB);
    }

    [Theory]
    [InlineData(WorkStateStore.JournalStartupCacheMinMiB)]
    [InlineData(WorkStateStore.JournalStartupCacheMaxMiB)]
    public void BoundsSurviveAllCopiesProfilePersistenceAndPortableExport(int value)
    {
        using TempDirectory directory = new();
        Config original = new() { JournalStartupCacheMiB = value };
        original.Validate();
        Config draft = original.Clone();
        Config live = new();
        live.CopySettingsFieldsFrom(draft);
        Config copy = new();
        copy.CopyFrom(live);
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        var export = SettingsTransfer.Export(loaded);
        Assert.Equal(value, export[nameof(Config.JournalStartupCacheMiB)]!.GetValue<int>());
        Config restored = JsonSerializer.Deserialize(export.ToJsonString(), ConfigJsonContext.Default.Config)!;
        restored.Validate();
        foreach (Config config in new[] { draft, live, copy, loaded, restored })
            Assert.Equal(value, config.JournalStartupCacheMiB);
    }

    [Theory]
    [InlineData(WorkStateStore.JournalStartupCacheMinMiB - 1)]
    [InlineData(WorkStateStore.JournalStartupCacheMaxMiB + 1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void OutOfRangeSettingsAreRejectedWithoutChangingTheLiveValue(int value)
    {
        Config invalid = new() { JournalStartupCacheMiB = value };
        Config live = new();
        Assert.Equal(nameof(Config.JournalStartupCacheMiB), Assert.Throws<ArgumentOutOfRangeException>(invalid.Validate).ParamName);
        Assert.Equal(nameof(Config.JournalStartupCacheMiB),
            Assert.Throws<ArgumentOutOfRangeException>(() => live.CopySettingsFieldsFrom(invalid)).ParamName);
        Assert.Equal(WorkStateStore.JournalStartupCacheDefaultMiB, live.JournalStartupCacheMiB);
    }

    [Fact]
    public void StorageLimitsHasAnAccessibleIntegerRowWithTheStoreBounds()
    {
        XDocument markup = XDocument.Load(MarkupPath());
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => Assert.Single(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == name);
        XElement field = Named("JournalStartupCacheMiBInput");
        Assert.Equal(WorkStateStore.JournalStartupCacheMinMiB.ToString(CultureInfo.InvariantCulture), (string?)field.Attribute("Minimum"));
        Assert.Equal(WorkStateStore.JournalStartupCacheMaxMiB.ToString(CultureInfo.InvariantCulture), (string?)field.Attribute("Maximum"));
        Assert.Equal("1", (string?)field.Attribute("Increment"));
        Assert.Equal("{Binding JournalStartupCacheMiB, Mode=TwoWay}", (string?)field.Attribute("Value"));
        Assert.Equal("{Binding ElementName=JournalStartupCacheMiBFieldLabel}", (string?)field.Attribute("AutomationProperties.LabeledBy"));
        Assert.Equal("{Binding JournalStartupCacheMiBHelp}", (string?)field.Attribute("AutomationProperties.HelpText"));
        Assert.Equal("Assertive", (string?)Named("JournalStartupCacheMiBInputError").Attribute("AutomationProperties.LiveSetting"));
        Assert.Contains(Named("SettingsWorkerBudgetsPage"), field.Ancestors());
    }

    private static string MarkupPath([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../Desktop/Views/Settings/SettingsEditor.axaml"));
}
