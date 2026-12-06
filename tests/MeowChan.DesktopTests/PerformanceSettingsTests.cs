using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Performance;

namespace MeowChan.DesktopTests;

public sealed class PerformanceSettingsTests
{
    private static readonly (string Property, int Default, int Minimum, int Maximum)[] Limits =
    [
        (nameof(Config.PerfSampleIntervalMs), 2000, 500, 60_000),
        (nameof(Config.PerfHistorySamples), 180, 30, 3600),
        (nameof(Config.PerfExportMinutes), 180, 10, 1440),
        (nameof(Config.PerfUnattributedReadThresholdMiB), 64, 1, 16384),
        (nameof(Config.PerfUnattributedReadMinutes), 2, 1, 60)
    ];

    private static int Get(Config config, string property) => (int)typeof(Config).GetProperty(property)!.GetValue(config)!;
    private static void Set(Config config, string property, int value) => typeof(Config).GetProperty(property)!.SetValue(config, value);
    private static int Constant(string name) => (int)typeof(Config).GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

    [Fact]
    public void EveryPerformanceLimitHasDocumentedDefaultMinimumAndMaximum()
    {
        Config defaults = new();
        foreach ((string property, int fallback, int minimum, int maximum) in Limits)
        {
            Assert.Equal(fallback, Get(defaults, property));
            Assert.Equal(fallback, Constant(property + "Default"));
            Assert.Equal(minimum, Constant(property + "Minimum"));
            Assert.Equal(maximum, Constant(property + "Maximum"));
            defaults.Validate();

            foreach (int valid in new[] { minimum, maximum })
            {
                Config candidate = defaults.Clone();
                Set(candidate, property, valid);
                candidate.Validate();
            }

            foreach (int invalid in new[] { minimum - 1, maximum + 1, 0, -1, int.MinValue, int.MaxValue })
            {
                if (invalid >= minimum && invalid <= maximum) continue;
                Config candidate = defaults.Clone();
                Set(candidate, property, invalid);
                Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
                Assert.Throws<ArgumentOutOfRangeException>(() => new Config().CopySettingsFieldsFrom(candidate));
            }
        }
    }

    [Fact]
    public void OptionsFromConfigAndNormalizationClampOutOfRangeValues()
    {
        PerformanceMonitorOptions defaults = PerformanceMonitorOptions.FromConfig(new Config());
        Assert.Equal(PerformanceMonitorOptions.Default, defaults);
        Assert.Equal((2000, 180, 180), (defaults.SampleIntervalMs, defaults.HistorySamples, defaults.ExportMinutes));
        Assert.Equal(64, defaults.UnattributedReadThresholdMiB);
        Assert.Equal(2, defaults.UnattributedReadMinutes);

        PerformanceMonitorOptions low = new PerformanceMonitorOptions
        {
            SampleIntervalMs = 1,
            HistorySamples = 1,
            ExportMinutes = 1,
            UnattributedReadThresholdMiB = 0,
            UnattributedReadMinutes = 0
        }.Normalized();
        Assert.Equal((500, 30, 10), (low.SampleIntervalMs, low.HistorySamples, low.ExportMinutes));
        Assert.Equal(1, low.UnattributedReadThresholdMiB);
        Assert.Equal(1, low.UnattributedReadMinutes);

        PerformanceMonitorOptions high = new PerformanceMonitorOptions
        {
            SampleIntervalMs = 999_999,
            HistorySamples = 999_999,
            ExportMinutes = 999_999,
            UnattributedReadThresholdMiB = 999_999,
            UnattributedReadMinutes = 999_999
        }.Normalized();
        Assert.Equal((60_000, 3600, 1440), (high.SampleIntervalMs, high.HistorySamples, high.ExportMinutes));
        Assert.Equal(16384, high.UnattributedReadThresholdMiB);
        Assert.Equal(60, high.UnattributedReadMinutes);
    }

    [Fact]
    public void PerformanceSettingsSurviveCloneCopiesDiskRoundTripAndPortableExport()
    {
        using TempDirectory directory = new();
        Config original = new()
        {
            PerfSampleIntervalMs = 5000,
            PerfHistorySamples = 600,
            PerfExportMinutes = 720,
            PerfUnattributedReadThresholdMiB = 128,
            PerfUnattributedReadMinutes = 5
        };

        Config clone = original.Clone();
        Config live = new();
        live.CopySettingsFieldsFrom(clone);
        Config copy = new();
        copy.CopyFrom(live);
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);

        JsonObject exported = SettingsTransfer.Export(loaded, "1.2.0");
        Config imported = exported.Deserialize(ConfigJsonContext.Default.Config)!;

        foreach (Config candidate in new[] { clone, live, copy, loaded, imported })
        {
            Assert.Equal(5000, candidate.PerfSampleIntervalMs);
            Assert.Equal(600, candidate.PerfHistorySamples);
            Assert.Equal(720, candidate.PerfExportMinutes);
            Assert.Equal(128, PerformanceMonitorOptions.FromConfig(candidate).UnattributedReadThresholdMiB);
            Assert.Equal(5, candidate.PerfUnattributedReadMinutes);
            Assert.Equal(5, PerformanceMonitorOptions.FromConfig(candidate).UnattributedReadMinutes);
        }
    }

    [Fact]
    public void OnDeserializedClampsOutOfRangeUnattributedReadMinutes()
    {
        Config low = JsonSerializer.Deserialize("""{"PerfUnattributedReadMinutes":0}""", ConfigJsonContext.Default.Config)!;
        Config high = JsonSerializer.Deserialize("""{"PerfUnattributedReadMinutes":120}""", ConfigJsonContext.Default.Config)!;

        Assert.Equal(Config.PerfUnattributedReadMinutesMinimum, low.PerfUnattributedReadMinutes);
        Assert.Equal(Config.PerfUnattributedReadMinutesMaximum, high.PerfUnattributedReadMinutes);
    }
}
