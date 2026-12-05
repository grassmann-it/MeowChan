using System.Globalization;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

/// <summary>
/// SQLite tuning limits: defaults, ranges, clamping, portable transfer, SettingsEditor rows,
/// localization across built-in and bundled language packs, live DesktopSessionHost wiring and HiddenMemoryTrim hooks.
/// </summary>
[Collection("Localization")]
public sealed class SqliteTuningSettingsTests : IDisposable
{
    public SqliteTuningSettingsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private sealed record IntSetting(Func<Config, int> Get, Action<Config, int> Set, int Default, int Minimum, int Maximum);

    private static readonly Dictionary<string, IntSetting> Settings = new()
    {
        [nameof(Config.SqliteArchiveCacheMiB)] = new(
            config => config.SqliteArchiveCacheMiB,
            (config, value) => config.SqliteArchiveCacheMiB = value,
            Config.SqliteArchiveCacheMiBDefault,
            Config.SqliteArchiveCacheMiBMinimum,
            Config.SqliteArchiveCacheMiBMaximum),
        [nameof(Config.SqliteWorkCacheMiB)] = new(
            config => config.SqliteWorkCacheMiB,
            (config, value) => config.SqliteWorkCacheMiB = value,
            Config.SqliteWorkCacheMiBDefault,
            Config.SqliteWorkCacheMiBMinimum,
            Config.SqliteWorkCacheMiBMaximum),
        [nameof(Config.SqliteMmapMiB)] = new(
            config => config.SqliteMmapMiB,
            (config, value) => config.SqliteMmapMiB = value,
            Config.SqliteMmapMiBDefault,
            Config.SqliteMmapMiBMinimum,
            Config.SqliteMmapMiBMaximum),
        [nameof(Config.SqliteWalCheckpointMiB)] = new(
            config => config.SqliteWalCheckpointMiB,
            (config, value) => config.SqliteWalCheckpointMiB = value,
            Config.SqliteWalCheckpointMiBDefault,
            Config.SqliteWalCheckpointMiBMinimum,
            Config.SqliteWalCheckpointMiBMaximum),
    };

    public static TheoryData<string, int, int, int> ExpectedRanges => new()
    {
        { nameof(Config.SqliteArchiveCacheMiB), ProfileSqliteTuning.DefaultArchiveCacheMiB, ProfileSqliteTuning.MinimumArchiveCacheMiB, ProfileSqliteTuning.MaximumArchiveCacheMiB },
        { nameof(Config.SqliteWorkCacheMiB), ProfileSqliteTuning.DefaultWorkCacheMiB, ProfileSqliteTuning.MinimumWorkCacheMiB, ProfileSqliteTuning.MaximumWorkCacheMiB },
        { nameof(Config.SqliteMmapMiB), ProfileSqliteTuning.DefaultMmapMiB, ProfileSqliteTuning.MinimumMmapMiB, ProfileSqliteTuning.MaximumMmapMiB },
        { nameof(Config.SqliteWalCheckpointMiB), ProfileSqliteTuning.DefaultWalCheckpointMiB, ProfileSqliteTuning.MinimumWalCheckpointMiB, ProfileSqliteTuning.MaximumWalCheckpointMiB },
    };

    [Theory]
    [MemberData(nameof(ExpectedRanges))]
    public void LimitsUsePlannedDefaultsAndOldProfilesStartWithDefaults(string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = Settings[name];
        Assert.Equal((defaultValue, minimum, maximum), (setting.Default, setting.Minimum, setting.Maximum));
        Assert.Equal(defaultValue, setting.Get(new Config()));
        Assert.Equal(defaultValue, setting.Get(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!));
        Assert.Equal(defaultValue, setting.Get(JsonSerializer.Deserialize<Config>("{}")!));
    }

    [Theory]
    [MemberData(nameof(ExpectedRanges))]
    public void LimitsSurvivePortableExportImportCopyAndClone(string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = Settings[name];
        foreach (int value in new[] { minimum, maximum, defaultValue == maximum ? minimum + 1 : defaultValue + 1 })
        {
            Config original = new();
            setting.Set(original, value);
            original.Validate();

            Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize(ConfigJsonContext.Default.Config)!;
            Config applied = new();
            applied.CopySettingsFieldsFrom(imported);
            Config copied = new();
            copied.CopyFrom(applied);

            foreach (Config config in new[] { imported, applied, copied, copied.Clone() })
                Assert.Equal(value, setting.Get(config));
        }
    }

    [Theory]
    [MemberData(nameof(ExpectedRanges))]
    public void InvalidLimitsFailValidationAndClampOnDeserialization(string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = Settings[name];
        Assert.InRange(defaultValue, minimum, maximum);

        foreach ((int invalid, int clamped) in new[] { (minimum - 1, minimum), (maximum + 1, maximum), (int.MinValue, minimum) })
        {
            Config draft = new();
            setting.Set(draft, invalid);
            Assert.Equal(name, Assert.Throws<ArgumentOutOfRangeException>(draft.Validate).ParamName);

            string serialized = JsonSerializer.Serialize(draft, ConfigJsonContext.Default.Config);
            Config loaded = JsonSerializer.Deserialize(serialized, ConfigJsonContext.Default.Config)!;
            Assert.Equal(clamped, setting.Get(loaded));
            loaded.Validate();
        }
    }

    [Theory]
    [MemberData(nameof(ExpectedRanges))]
    public void EditorShowsValidatesSavesAndResetsSqliteTuningLimits(string name, int defaultValue, int minimum, int maximum) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        IntSetting setting = Settings[name];
        Config? saved = null;
        Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
        setting.Set(config, maximum);

        using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
            control => AutomationProperties.GetAutomationId(control) == name + "Input");
        Assert.Equal(((decimal)minimum, (decimal)maximum, (decimal?)maximum), (input.Minimum, input.Maximum, input.Value));
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
        Assert.Contains(Texts.T("settings.unitMiB"), AutomationProperties.GetHelpText(input) ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(name + "Input", editor.ResettableInputNames);

        input.Text = (maximum + 1).ToString(CultureInfo.InvariantCulture);
        ClickSave(editor);
        Assert.True(editor.HasError);
        Assert.Null(saved);

        editor.ComposeRowMenu(input)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
        Assert.Equal(defaultValue, input.Value);

        ClickSave(editor);
        BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the SQLite tuning limit to save"));
        Assert.False(editor.HasError, editor.ErrorMessage);
        Assert.Equal(defaultValue, setting.Get(Assert.IsType<Config>(saved)));

        input.Value = maximum;
        editor.ResetDraft(SettingsEditor.SettingsResetScope.WorkerBudgets);
        Assert.Equal(defaultValue, input.Value);
    });

    [Fact]
    public async Task HostAppliesSqliteTuningAtStartupAndLiveAfterSettingsChange()
    {
        using TempDirectory directory = new();
        new Config
        {
            AutomaticUpdateChecks = false,
            SaveUrlsOnExit = false,
            DownloadPath = Path.Combine(directory.Path, "media"),
            SqliteArchiveCacheMiB = 8,
            SqliteWorkCacheMiB = 4,
            SqliteMmapMiB = 16,
            SqliteWalCheckpointMiB = 12,
        }.SaveConfig(directory.Path);

        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        Assert.Equal((8, 4, 16, 12),
            (host.SqliteTuning.ArchiveCacheMiB, host.SqliteTuning.WorkCacheMiB, host.SqliteTuning.MmapMiB, host.SqliteTuning.WalCheckpointMiB));

        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Config draft = host.Config.Clone();
        draft.SqliteArchiveCacheMiB = 12;
        draft.SqliteWorkCacheMiB = 6;
        draft.SqliteMmapMiB = 0;
        draft.SqliteWalCheckpointMiB = 16;
        await host.ApplySettingsAsync(draft).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal((12, 6, 0, 16),
            (host.SqliteTuning.ArchiveCacheMiB, host.SqliteTuning.WorkCacheMiB, host.SqliteTuning.MmapMiB, host.SqliteTuning.WalCheckpointMiB));
        Config persisted = Config.LoadConfig(directory.Path);
        Assert.Equal((12, 6, 0, 16),
            (persisted.SqliteArchiveCacheMiB, persisted.SqliteWorkCacheMiB, persisted.SqliteMmapMiB, persisted.SqliteWalCheckpointMiB));
    }

    [Fact]
    public void HiddenMemoryTrimInvokesRegisteredDatabaseCallbacksAndStopsAfterUnregister()
    {
        int calls = 0;
        Action callback = () => Interlocked.Increment(ref calls);
        long beforeInvocations = HiddenMemoryTrim.DatabaseTrimInvocations;

        HiddenMemoryTrim.RegisterDatabaseTrim(callback);
        try
        {
            HiddenMemoryTrim.RunPostBurstTrim();
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.True(HiddenMemoryTrim.DatabaseTrimInvocations > beforeInvocations);

            Assert.True(HiddenMemoryTrim.Run(() => true));
            Assert.Equal(2, Volatile.Read(ref calls));
        }
        finally
        {
            HiddenMemoryTrim.UnregisterDatabaseTrim(callback);
        }

        HiddenMemoryTrim.RunPostBurstTrim();
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Theory]
    [InlineData("budgets.sqliteArchiveCacheMiB", false)]
    [InlineData("budgets.sqliteArchiveCacheMiBHint", true)]
    [InlineData("budgets.sqliteWorkCacheMiB", false)]
    [InlineData("budgets.sqliteWorkCacheMiBHint", true)]
    [InlineData("budgets.sqliteMmapMiB", false)]
    [InlineData("budgets.sqliteMmapMiBHint", true)]
    [InlineData("budgets.sqliteWalCheckpointMiB", false)]
    [InlineData("budgets.sqliteWalCheckpointMiBHint", true)]
    public void SqliteTuningTextsExistAndFormatAcrossAllBuiltInAndBundledLanguages(string key, bool isHint)
    {
        string english = BuiltInCatalog.English[key];
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
        Assert.Contains(BackgroundPolicyCatalog.Entries, entry => entry.Key == key);

        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream? packStream = Texts.OpenBundledPack(code);
            Assert.NotNull(packStream);
            using JsonDocument pack = JsonDocument.Parse(packStream);
            string translated = pack.RootElement.GetProperty("strings").GetProperty(key).GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(translated), $"{code}/{key} is empty");
            Assert.NotEqual(english, translated);
        }

        foreach (var language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string formatted = isHint ? Texts.T(key, 4, 1, 64) : Texts.T(key);
            Assert.NotEqual(key, formatted);
            Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
            Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
            Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);
        }
    }

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
