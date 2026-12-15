using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using MeowChan.Persistence;
using Xunit;

namespace MeowChan.DesktopTests;

public sealed class SettingsNumericRepairTests
{
    [Fact]
    public void StartupRepairsOnlyTheAffectedValuesAndKeepsTheOriginalBytes()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, "settings.json");
        const string input = """
            {
              "SchemaVersion": 1,
              "Language": "de",
              "RecheckTimer": -100,
              "BandwidthLimiter": 999999999999999999999999,
              "MaxParallelDownloads": "many",
              "BooruSearchTabs": 1000,
              "BooruDetailTagColumnsMinimumWidth": 319,
              "BooruDetailFilterDelayMs": -1,
              "BooruDetailMainTagLimit": "many",
              "WindowHeight": 1.5,
              "PhotoHashDistance": -5,
              "ReaderFoldLines": null,
              "AdaptiveRecheckMaximumSeconds": 40,
              "AdaptiveRecheckStartSeconds": 60,
              "LayoutProfiles": { "Advanced": {
                "ArchiveSplitWidth": 4,
                "ColumnWidths": { "Title": 12, "Size": 145 },
                "ColumnVisibility": { "Title": false }
              } },
              "FutureSettings": { "numbers": [17, 29], "text": "é" }
            }
            """;
        File.WriteAllText(path, input, Encoding.Unicode);
        byte[] original = File.ReadAllBytes(path);
        string previous = path + ".bak";
        File.WriteAllText(previous, """{"SchemaVersion":1,"Language":"es","RecheckTimer":120}""");

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using var admission = lease.Admission.EnterStartupWriter();
        Config loaded = Config.LoadConfig(profile.Path, lease);
        Assert.True(loaded.AllowsOrdinaryWrites);
        Assert.Equal("de", loaded.Language);
        Assert.Equal(10, loaded.RecheckTimer);
        Assert.Equal(Config.BandwidthLimiterMaximumBytes, loaded.BandwidthLimiter);
        Assert.Equal(new Config().MaxParallelDownloads, loaded.MaxParallelDownloads);
        Assert.Equal(Config.BooruSearchTabsMaximum, loaded.BooruSearchTabs);
        Assert.Equal(Config.BooruDetailTagColumnsMinimumWidthMinimum, loaded.BooruDetailTagColumnsMinimumWidth);
        Assert.Equal(0, loaded.BooruDetailFilterDelayMs);
        Assert.Equal(Config.BooruDetailMainTagLimitDefault, loaded.BooruDetailMainTagLimit);
        Assert.Equal(240, loaded.WindowHeight);
        Assert.Equal(0, loaded.PhotoHashDistance);
        Assert.Equal(new Config().ReaderFoldLines, loaded.ReaderFoldLines);
        Assert.Equal(40, loaded.AdaptiveRecheckStartSeconds);
        Assert.Equal(Config.ArchiveSplitWidthMinimum, loaded.GetLayoutProfile("Advanced").ArchiveSplitWidth);
        Assert.Equal(24, loaded.GetLayoutProfile("Advanced").ColumnWidths["Title"]);
        Assert.Equal(original, File.ReadAllBytes(path));

        loaded.PersistNumericRepair(lease, admission);
        string backup = Assert.Single(Directory.GetFiles(profile.Path, "settings.json.corrupt-*"));
        Assert.Equal(original, File.ReadAllBytes(backup));
        Assert.Contains("\"Language\":\"es\"", File.ReadAllText(previous));

        var corrected = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var before = JsonNode.Parse(input)!.AsObject();
        Assert.True(JsonNode.DeepEquals(before["FutureSettings"], corrected["FutureSettings"]));
        Assert.True(JsonNode.DeepEquals(before["LayoutProfiles"]!["Advanced"]!["ColumnVisibility"],
            corrected["LayoutProfiles"]!["Advanced"]!["ColumnVisibility"]));
        Assert.Equal(145, corrected["LayoutProfiles"]!["Advanced"]!["ColumnWidths"]!["Size"]!.GetValue<int>());
        Assert.Equal(Config.BooruDetailTagColumnsMinimumWidthMinimum,
            corrected[nameof(Config.BooruDetailTagColumnsMinimumWidth)]!.GetValue<int>());
        Assert.False(corrected.ContainsKey(nameof(Config.DownloadPath)));

        string notice = Assert.IsType<string>(loaded.TakeNumericRepairNotice());
        Assert.Contains(Path.GetFileName(backup), notice);
        foreach (string key in new[] { "RecheckTimer", "BandwidthLimiter", "MaxParallelDownloads", "BooruSearchTabs",
            nameof(Config.BooruDetailTagColumnsMinimumWidth), nameof(Config.BooruDetailFilterDelayMs),
            nameof(Config.BooruDetailMainTagLimit),
            "WindowHeight", "PhotoHashDistance", "ReaderFoldLines", "AdaptiveRecheckStartSeconds",
            "LayoutProfiles.Advanced.ArchiveSplitWidth", "LayoutProfiles.Advanced.ColumnWidths.Title" })
            Assert.Contains(key + " → ", notice);
        Assert.Null(loaded.TakeNumericRepairNotice());

        loaded.Clone().SaveConfigAdmitted(profile.Path, admission);
        JsonNode saved = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.True(JsonNode.DeepEquals(before["FutureSettings"], saved["FutureSettings"]));

        Config restarted = Config.LoadConfig(profile.Path, lease);
        restarted.PersistNumericRepair(lease, admission);
        Assert.Null(restarted.TakeNumericRepairNotice());
        Assert.Equal(backup, Directory.GetFiles(profile.Path, "settings.json.corrupt-*").Single());
    }

    [Fact]
    public void AProfileWithOldDockAndColumnWidthsLoadsAndSavesWithoutCorruptionNotice()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, "settings.json");
        File.WriteAllText(path, """
            {"SchemaVersion":1,"Theme":"ClassicDark","InspectorMediaInfoWidth":260,"WindowWidth":952,"WindowHeight":682,
             "WindowPositionX":581,"WindowPositionY":0,"DownloadsDetailsListRows":1,
             "LayoutProfiles":{"Advanced":{"ColumnWidths":{"Title":12,"Size":145}}}}
            """);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using var admission = lease.Admission.EnterStartupWriter();
        Config loaded = Config.LoadConfig(profile.Path, lease);
        Assert.True(loaded.AllowsOrdinaryWrites);
        Assert.Equal(260, loaded.InspectorMediaInfoWidth);
        Assert.Equal(0d, loaded.WindowPositionY);
        Assert.Equal(Config.DownloadsDetailsListRowsMinimum, loaded.DownloadsDetailsListRows);
        Assert.Equal(24d, loaded.GetLayoutProfile("Advanced").ColumnWidths["Title"]);
        Assert.Equal("Dark", loaded.Theme);
        loaded.PersistNumericRepair(lease, admission);
        Assert.Null(loaded.TakeNumericRepairNotice());
        Assert.Empty(Directory.GetFiles(profile.Path, "settings.json.corrupt-*"));
        var persisted = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(260, persisted["InspectorMediaInfoWidth"]!.GetValue<int>());
        Assert.Equal("Dark", persisted["Theme"]!.GetValue<string>());
    }

    [Fact]
    public void AnOldMediaWidthAboveTheNewMaximumClampsSilently()
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, "settings.json");
        File.WriteAllText(path, """{"SchemaVersion":1,"InspectorMediaInfoWidth":600}""");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using var admission = lease.Admission.EnterStartupWriter();
        Config loaded = Config.LoadConfig(profile.Path, lease);
        Assert.Equal(Config.InspectorMediaInfoWidthMaximum, loaded.InspectorMediaInfoWidth);
        loaded.PersistNumericRepair(lease, admission);
        Assert.Null(loaded.TakeNumericRepairNotice());
        Assert.Empty(Directory.GetFiles(profile.Path, "settings.json.corrupt-*"));
    }

    [Fact]
    public void SavedDefaultsAndTheAutomaticDockWidthNeedNoRepair()
    {
        using TempDirectory profile = new();
        Config seed = Config.LoadConfig(profile.Path);
        seed.SaveConfig();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using var admission = lease.Admission.EnterStartupWriter();
        Config loaded = Config.LoadConfig(profile.Path, lease);
        loaded.PersistNumericRepair(lease, admission);
        Assert.Equal(0, loaded.TaggingPanelStageWidth);
        Assert.Null(loaded.TakeNumericRepairNotice());
        Assert.Empty(Directory.GetFiles(profile.Path, "settings.json.corrupt-*"));
    }

    [Theory]
    [InlineData("{\"SchemaVersion\":2,\"MaxParallelDownloads\":0}")]
    [InlineData("{\"SchemaVersion\":1,\"MaxParallelDownloads\":0,\"Language\":")]
    public void UnsupportedOrUnreadableDocumentsStillRequireRecovery(string input)
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, "settings.json");
        File.WriteAllText(path, input);
        Config config = Config.LoadConfig(profile.Path);
        Assert.False(config.AllowsOrdinaryWrites);
        Assert.Equal(input, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(profile.Path, "settings.json.corrupt-*"));
    }
}
