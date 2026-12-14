using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Performance;

namespace MeowChan.DesktopTests;

public sealed class PerformanceSettingsTests
{
    private static readonly (string Property, int Default, int Minimum, int Maximum)[] Limits =
    [
        (nameof(Config.PerfSampleIntervalMs), 2000, 500, 60_000),
        (nameof(Config.PerfBackgroundIntervalSeconds), 10, 2, 60),
        (nameof(Config.PerfHistorySamples), 180, 30, 3600),
        (nameof(Config.PerfGraphMinutes), 6, 1, 60),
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
        Assert.Equal(10, defaults.BackgroundIntervalSeconds);
        Assert.True(defaults.RecordInBackground);
        Assert.Equal(6, defaults.GraphMinutes);
        Assert.False(defaults.CpuSingleCore);
        Assert.Equal(181, defaults.HistoryCapacity);
        PerformanceMonitorOptions longHistory = defaults with { SampleIntervalMs = 500, GraphMinutes = 60 };
        Assert.Equal(2048, longHistory.HistoryCapacity);
        Assert.Equal(7201, (longHistory with { HistoryMiB = 32 }).HistoryCapacity);
        Assert.Equal(64, defaults.UnattributedReadThresholdMiB);
        Assert.Equal(2, defaults.UnattributedReadMinutes);

        PerformanceMonitorOptions low = new PerformanceMonitorOptions
        {
            SampleIntervalMs = 1,
            BackgroundIntervalSeconds = 1,
            HistorySamples = 1,
            GraphMinutes = 0,
            ExportMinutes = 1,
            UnattributedReadThresholdMiB = 0,
            UnattributedReadMinutes = 0
        }.Normalized();
        Assert.Equal((500, 30, 10), (low.SampleIntervalMs, low.HistorySamples, low.ExportMinutes));
        Assert.Equal(2, low.BackgroundIntervalSeconds);
        Assert.Equal(1, low.GraphMinutes);
        Assert.Equal(1, low.UnattributedReadThresholdMiB);
        Assert.Equal(1, low.UnattributedReadMinutes);

        PerformanceMonitorOptions high = new PerformanceMonitorOptions
        {
            SampleIntervalMs = 999_999,
            BackgroundIntervalSeconds = 999_999,
            HistorySamples = 999_999,
            GraphMinutes = 999_999,
            ExportMinutes = 999_999,
            UnattributedReadThresholdMiB = 999_999,
            UnattributedReadMinutes = 999_999
        }.Normalized();
        Assert.Equal((60_000, 3600, 1440), (high.SampleIntervalMs, high.HistorySamples, high.ExportMinutes));
        Assert.Equal(60, high.BackgroundIntervalSeconds);
        Assert.Equal(60, high.GraphMinutes);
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
            PerfBackgroundIntervalSeconds = 25,
            PerfRecordInBackground = false,
            PerfHistorySamples = 600,
            PerfGraphMinutes = 30,
            PerfCpuSingleCore = true,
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
            PerformanceMonitorOptions options = PerformanceMonitorOptions.FromConfig(candidate);
            Assert.Equal(25, options.BackgroundIntervalSeconds);
            Assert.False(options.RecordInBackground);
            Assert.Equal(30, options.GraphMinutes);
            Assert.True(options.CpuSingleCore);
            Assert.Equal(720, candidate.PerfExportMinutes);
            Assert.Equal(128, PerformanceMonitorOptions.FromConfig(candidate).UnattributedReadThresholdMiB);
            Assert.Equal(5, candidate.PerfUnattributedReadMinutes);
            Assert.Equal(5, PerformanceMonitorOptions.FromConfig(candidate).UnattributedReadMinutes);
        }
    }

    [Fact]
    public void ExistingProfilesDefaultToBackgroundRecordingAndClampEditedIntervals()
    {
        Config existing = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.True(existing.PerfRecordInBackground);
        Assert.Equal(10, existing.PerfBackgroundIntervalSeconds);

        Config low = JsonSerializer.Deserialize("""{"PerfBackgroundIntervalSeconds":0}""", ConfigJsonContext.Default.Config)!;
        Config high = JsonSerializer.Deserialize("""{"PerfBackgroundIntervalSeconds":120}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(2, low.PerfBackgroundIntervalSeconds);
        Assert.Equal(60, high.PerfBackgroundIntervalSeconds);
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

[Collection("Localization")]
public sealed class PerformanceSettingsLocalizationTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public PerformanceSettingsLocalizationTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void FieldLabelWithUnitRecognizesFullWidthParenthesesWithoutDuplicatingUnits()
    {
        Assert.Equal("内訳不明の読み込みの通知しきい値（MiB/min）",
            SettingsEditor.FieldLabelWithUnit("内訳不明の読み込みの通知しきい値（MiB/min）", "メビバイト毎分 (MiB/min)"));
        Assert.Equal("未归属读取量提示阈值（MiB/min）",
            SettingsEditor.FieldLabelWithUnit("未归属读取量提示阈值（MiB/min）", "每分钟兆二进制字节 (MiB/min)"));
        Assert.Equal("パフォーマンス TSV エクスポート履歴（分）",
            SettingsEditor.FieldLabelWithUnit("パフォーマンス TSV エクスポート履歴（分）", "分"));
        Assert.Equal("性能 TSV 导出历史（分钟）",
            SettingsEditor.FieldLabelWithUnit("性能 TSV 导出历史（分钟）", "分钟"));
        Assert.Equal("帯域幅の上限 (MiB/s)",
            SettingsEditor.FieldLabelWithUnit("帯域幅の上限 (MiB/s)", "メビバイト毎秒（MiB/s）"));
        Assert.Equal("Unattributed read threshold (Mebibytes per minute (MiB/min))",
            SettingsEditor.FieldLabelWithUnit("Unattributed read threshold", "Mebibytes per minute (MiB/min)"));
    }

    [Fact]
    public void PerfUnattributedReadThresholdUsesLocalizedMiBPerMinuteUnitInHelpAndValidationAcrossAllLanguages() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            Config config = new()
            {
                WorkspaceMode = "Advanced",
                DownloadPath = Path.Combine(directory.Path, "media")
            };
            using SettingsEditor editor = new(config, _ => Task.CompletedTask) { IsAvailable = true };

            NumericUpDown input = editor.FindControl<NumericUpDown>("PerfUnattributedReadThresholdMiBInput")!;
            TextBlock error = editor.FindControl<TextBlock>("PerfUnattributedReadThresholdMiBInputError")!;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;

            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Dispatcher.UIThread.RunJobs();

                string unit = Texts.T("settings.unitMiBPerMinute");
                string expectedHelp = unit + ". " + Texts.T("perf.settings.unattributedRead.hint") + " "
                    + Texts.T("settings.booruList.default", Texts.Number(Config.PerfUnattributedReadThresholdMiBDefault) + " MiB/min") + " · "
                    + Texts.T("settings.reader.range", Texts.Number(Config.PerfUnattributedReadThresholdMiBMinimum) + " MiB/min",
                        Texts.Number(Config.PerfUnattributedReadThresholdMiBMaximum) + " MiB/min");
                Assert.Equal(expectedHelp, editor.PerfUnattributedReadThresholdMiBHelp);
                Assert.Equal(expectedHelp, AutomationProperties.GetHelpText(input));

                var field = Assert.Single(editor.StatisticsNumericFields(),
                    item => item.Input.Name == "PerfUnattributedReadThresholdMiBInput");
                Assert.Equal(unit, field.Unit);
                Assert.NotEqual("MiB/min", field.Unit);

                string label = Texts.T("perf.settings.unattributedRead");
                Assert.Equal(label, SettingsEditor.FieldLabelWithUnit(label, unit));
            }

            Texts.SetLanguage("ja");
            Dispatcher.UIThread.RunJobs();
            input.Text = (Config.PerfUnattributedReadThresholdMiBMaximum + 1).ToString(CultureInfo.InvariantCulture);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => editor.HasError, "invalid unattributed read threshold rejected");
            Assert.True(error.IsVisible);

            foreach (string code in new[] { "ja", "zh-Hans", "de", "en" })
            {
                Texts.SetLanguage(code);
                Dispatcher.UIThread.RunJobs();

                string expectedError = Texts.T("settings.fieldInteger",
                    Texts.T("perf.settings.unattributedRead"),
                    Config.PerfUnattributedReadThresholdMiBMinimum,
                    Config.PerfUnattributedReadThresholdMiBMaximum);
                Assert.Equal(expectedError, error.Text);
                Assert.Equal(expectedError, editor.PerfUnattributedReadThresholdMiBHelp);
                Assert.Equal(1, CountOccurrences(error.Text!, "MiB/min"));
            }

            Assert.Empty(Texts.Warnings);
        });

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
