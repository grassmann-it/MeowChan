using System.Reflection;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderSettingsPersistenceTests
{
    internal static PropertyInfo ConfigNumber(string name) =>
        typeof(Config).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    public static IEnumerable<object[]> Numbers()
    {
        yield return new object[] { nameof(Config.ReaderThumbnailWidth), 96, 64, 480 };
        yield return new object[] { nameof(Config.ReaderOpeningMediaWidth), 200, 120, 384 };
        yield return new object[] { nameof(Config.ArchiveThreadPreviewSize), 88, 64, 128 };
        yield return new object[] { nameof(Config.ReaderFoldLines), 24, 8, 400 };
        yield return new object[] { nameof(Config.ReaderPreviewLines), 8, 3, 40 };
        yield return new object[] { nameof(Config.ReaderPreviewDelayMs), 300, 0, 2000 };
        yield return new object[] { nameof(Config.ReaderReplyStep), 5, 1, 50 };
        yield return new object[] { nameof(Config.ReaderReplyLines), 4, 1, 20 };
        yield return new object[] { nameof(Config.ReaderThreadingDepth), 6, 1, 16 };
        yield return new object[] { nameof(Config.GalleryFitMaxUpscalePercent), 200, 100, 1600 };
        yield return new object[] { nameof(Config.GalleryMaxZoomPercent), 1600, 200, 6400 };
        yield return new object[] { nameof(Config.PostFilterRuleLimit), 200, 20, 2000 };
        yield return new object[] { nameof(Config.HiddenPostLimit), 10000, 1000, 100000 };
        yield return new object[] { nameof(Config.ReadingHistoryLimit), 50, 10, 500 };
        yield return new object[] { nameof(Config.ReadingHistoryMenuEntries), 10, 3, 25 };
        yield return new object[] { nameof(Config.ReaderTextlessMediaWidth), 360, 120, 960 };
        yield return new object[] { nameof(Config.ReaderFocusedMediaScalePercent), 200, 100, 400 };
        yield return new object[] { nameof(Config.ReaderFocusedPostTopPaddingPercent), 8, 0, 25 };
        yield return new object[] { nameof(Config.ReaderHoverEnlargeSize), 640, 240, 1600 };
        yield return new object[] { nameof(Config.ReaderHoverEnlargeDelayMs), 350, 100, 2000 };
        yield return new object[] { nameof(Config.ReaderHoverVideoDelayMs), 250, 100, 2000 };
        yield return new object[] { nameof(Config.ReaderMediaSidebarWidth), 480, 240, 1200 };
        yield return new object[] { nameof(Config.ReaderMediaSidebarMinimumWidth), 1280, 800, 3840 };
        yield return new object[] { nameof(Config.ReaderContentMinimumWidth), 480, 480, 1200 };
        yield return new object[] { nameof(Config.MediaSidebarInfoMaximumShare), 40, 20, 60 };
        yield return new object[] { nameof(Config.ReaderInlineVideoMaxPlayers), 2, 1, 4 };
        yield return new object[] { nameof(Config.ReaderInlineVideoMaxFileMiB), 256, 1, 4096 };
        yield return new object[] { nameof(Config.SidebarPreviewMaximumPixels), 80_000_000, 1_000_000, 80_000_000 };
        yield return new object[] { nameof(Config.ReaderMediaStripLimit), 12, 2, 40 };
        yield return new object[] { nameof(Config.ReaderMediaGridTextLimit), 280, 0, 2000 };
        yield return new object[] { nameof(Config.ReaderPreviewPrefetchPosts), 8, 0, 50 };
        yield return new object[] { nameof(Config.ReaderPreviewSizeMemory), 20000, 1000, 200000 };
    }

    public static IEnumerable<object[]> ConfigNumbers()
    {
        foreach (object[] number in Numbers()) yield return number;
        yield return new object[] { nameof(Config.DeletionMarkLimit), 4096, 256, 100000 };
        yield return new object[] { nameof(Config.DeletionMarkFileLimitMiB), 2, 1, 32 };
        yield return new object[] { nameof(Config.MediaTrashDays), 0, 0, 365 };
        yield return new object[] { nameof(Config.MediaTrashGiB), 20, 1, 1024 };
        yield return new object[] { nameof(Config.MediaTrashWarning), 80, 1, 100 };
    }

    [Theory]
    [MemberData(nameof(ConfigNumbers))]
    public void DefaultsAndInclusiveBoundsMatchTheComponents(string name, int fallback, int min, int max)
    {
        var property = ConfigNumber(name);
        Assert.Equal(fallback, property.GetValue(new Config()));
        foreach (int value in new[] { min, max })
        {
            Config config = new(); property.SetValue(config, value); config.Validate();
        }
        foreach (int value in new[] { int.MinValue, min - 1, max + 1, int.MaxValue })
        {
            Config config = new(); property.SetValue(config, value);
            if (name is nameof(Config.SidebarPreviewMaximumPixels) or nameof(Config.MediaSidebarInfoMaximumShare))
                Assert.Equal(Math.Clamp(value, min, max), property.GetValue(config));
            else
            {
                Assert.Equal(name, Assert.Throws<ArgumentOutOfRangeException>(config.Validate).ParamName);
                Assert.Throws<ArgumentOutOfRangeException>(() => new Config().CopySettingsFieldsFrom(config));
            }
            Config loaded = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(config))!;
            Assert.Equal(Math.Clamp(value, min, max), property.GetValue(loaded));
        }
    }

    [Theory]
    [InlineData("{}", 0)]
    [InlineData("""{"MediaTrashDays":30}""", 0)]
    [InlineData("""{"MediaTrashDays":14}""", 14)]
    [InlineData("""{"MediaTrashDays":0}""", 0)]
    [InlineData("""{"MediaTrashDays":30,"MediaTrashSettingsVersion":1}""", 30)]
    public void TrashRetentionPreservesExplicitValuesAndDisablesTheOldImplicitDefault(string json, int expected)
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), json);
        Config settings = Config.LoadConfig(directory.Path);
        Assert.Equal(expected, settings.TrashPolicy.Days);
        settings.MediaTrashDays = 30;
        settings.SaveConfig(directory.Path);
        Assert.Equal(30, Config.LoadConfig(directory.Path).TrashPolicy.Days);
    }

    [Fact]
    public void ObsoleteMinimumFreeHeightIsIgnoredWhenLoadingAndExportingAProfile()
    {
        // Fable #3: the old value is ignored, while the profile and its other settings still load.
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            """{"MediaSidebarInfoMinimumFree":200,"ReaderMediaSidebarWidth":700,"MediaSidebarInfoMaximumShare":57}""");
        Config config = Config.LoadConfig(directory.Path);
        Assert.Null(config.LoadWarning);
        Assert.Equal(700, config.ReaderMediaSidebarWidth);
        Assert.Equal(57, config.MediaSidebarInfoMaximumShare);

        var exported = SettingsTransfer.Export(config, "1.1.2");
        Assert.False(exported.ContainsKey("MediaSidebarInfoMinimumFree"));
        Assert.Equal(700, exported[nameof(Config.ReaderMediaSidebarWidth)]!.GetValue<int>());
        config.SaveConfig(directory.Path);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.Path, "settings.json")));
        Assert.False(saved.RootElement.TryGetProperty("MediaSidebarInfoMinimumFree", out _));
    }

    [Fact]
    public void AllReaderSettingsSurviveCloneBothCopiesAndTwoReloads()
    {
        using TempDirectory directory = new();
        Config config = new() { ReaderDateStyle = "SinceOp", ReaderSpoilers = "Hover", GalleryFitUpscaleLimited = true };
        foreach (object[] row in ConfigNumbers()) ConfigNumber((string)row[0]).SetValue(config, row[3]);
        Config clone = config.Clone(), copy = new(), settings = new();
        copy.CopyFrom(clone); settings.CopySettingsFieldsFrom(copy);
        settings.SaveConfig(directory.Path);
        Config restarted = Config.LoadConfig(directory.Path); Assert.Null(restarted.LoadWarning);
        restarted.SaveConfig(directory.Path);
        Config second = Config.LoadConfig(directory.Path); Assert.Null(second.LoadWarning);
        foreach (Config current in new[] { clone, copy, settings, restarted, second })
        {
            Assert.Equal("SinceOp", current.ReaderDateStyle); Assert.Equal("Hover", current.ReaderSpoilers);
            Assert.True(current.GalleryFitUpscaleLimited);
            foreach (object[] row in ConfigNumbers()) Assert.Equal(row[3], ConfigNumber((string)row[0]).GetValue(current));
        }
    }

    [Theory]
    [InlineData("System", 120, 20)]
    [InlineData("Long", 241, 37)]
    [InlineData("SinceOp", 480, 200)]
    [InlineData("RelativeToNow", 365, 50)]
    public void DisplaySettingsSurviveTwoRestartsWithAnObsoletePageSizeInTheInitialProfile(string dateStyle, int width, int legacyPageSize)
    {
        using TempDirectory directory = new();
        Config config = JsonSerializer.Deserialize("{\"ReaderPageSize\":" + legacyPageSize + "}", ConfigJsonContext.Default.Config)!;
        config.MediaSidebarInfoMaximumShare = 57;
        config.ReaderDateStyle = dateStyle;
        config.ReaderThumbnailWidth = width;
        config.ReaderPostWidth = "Column";
        config.ReaderFoldLines = 31;
        config.ReaderPreviewDelayMs = 725;
        config = ReaderSettingsEditorTests.CaptureDraft(config, config.Clone());
        config.SaveConfig(directory.Path);
        for (int restart = 0; restart < 2; restart++)
        {
            config = Config.LoadConfig(directory.Path);
            Assert.Null(config.LoadWarning);
            Assert.Equal(dateStyle, config.ReaderDateStyle);
            Assert.Equal(57, config.MediaSidebarInfoMaximumShare);
            Assert.Equal(Enum.Parse<ReaderDateStyle>(dateStyle), ReaderSettingsPreferences.DateStyle(config));
            Assert.Equal(width, config.ReaderThumbnailWidth);
            Assert.DoesNotContain("ReaderPageSize", JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config), StringComparison.Ordinal);
            Assert.Equal("Column", config.ReaderPostWidth);
            Assert.Equal(31, config.ReaderFoldLines);
            Assert.Equal(725, config.ReaderPreviewDelayMs);
            config.SaveConfig(directory.Path);
        }
    }

    [Fact]
    public void AbsentOrUnknownPresentationChoicesKeepTheOldBehavior()
    {
        Config old = JsonSerializer.Deserialize<Config>("{}")!;
        foreach (object[] row in ConfigNumbers()) Assert.Equal(row[1], ConfigNumber((string)row[0]).GetValue(old));
        Assert.Equal(ReaderDateStyle.System, ReaderSettingsPreferences.DateStyle(old));
        Assert.Equal(ReaderSpoilerMode.Hide, ReaderSettingsPreferences.Spoilers(old));
        Assert.False(ReaderSettingsPreferences.Gallery(old).Limit);
        Config invalid = JsonSerializer.Deserialize<Config>("{\"ReaderDateStyle\":\"unknown\",\"ReaderSpoilers\":\"unknown\"}")!;
        Assert.Equal("System", invalid.ReaderDateStyle); Assert.Equal("Hide", invalid.ReaderSpoilers);
    }

    [Fact]
    public async Task FailedSaveDoesNotPublishReaderDraftOrChangeLiveStoreLimitsAndCanBeRetried()
    {
        using TempDirectory directory = new();
        Config initial = new() { AutomaticUpdateChecks = false, SaveUrlsOnExit = false,
            DownloadPath = Path.Combine(directory.Path, "media") };
        initial.SaveConfig(directory.Path);
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Config draft = host.Config.Clone();
        foreach (object[] row in ConfigNumbers()) ConfigNumber((string)row[0]).SetValue(draft, row[3]);
        draft.ReaderDateStyle = "Long";
        draft.ReaderSpoilers = "Always";
        draft.GalleryFitUpscaleLimited = true;
        Config candidate = ReaderSettingsEditorTests.CaptureDraft(host.Config, draft);
        // The deletion-mark limits are profile settings without a SettingsEditor row.
        candidate.DeletionMarkLimit = draft.DeletionMarkLimit;
        candidate.DeletionMarkFileLimitMiB = draft.DeletionMarkFileLimitMiB;
        draft = candidate;
        string path = Path.Combine(directory.Path, "settings.json");
        byte[] saved = File.ReadAllBytes(path);
        File.Delete(path);
        Directory.CreateDirectory(path); // Deterministic write failure; no permission/root assumptions.
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => host.ApplySettingsAsync(draft).WaitAsync(TimeSpan.FromSeconds(15)));
            foreach (object[] row in ConfigNumbers()) Assert.Equal(row[1], ConfigNumber((string)row[0]).GetValue(host.Config));
            Assert.Equal("System", host.Config.ReaderDateStyle);
            Assert.Equal("Hide", host.Config.ReaderSpoilers);
            Assert.False(host.Config.GalleryFitUpscaleLimited);
            Assert.Equal(initial.PostFilterRuleLimit, host.StoreLimits.PostFilterRules);
            Assert.Equal(initial.HiddenPostLimit, host.StoreLimits.HiddenPosts);
            Assert.Equal(initial.DeletionMarkLimit, host.StoreLimits.DeletionMarkEntries);
            Assert.Equal((long)initial.DeletionMarkFileLimitMiB * 1024 * 1024, host.StoreLimits.DeletionMarkFileBytes);
        }
        finally
        {
            Directory.Delete(path);
            File.WriteAllBytes(path, saved);
        }
        await host.ApplySettingsAsync(draft).WaitAsync(TimeSpan.FromSeconds(15));
        Config reloaded = Config.LoadConfig(directory.Path);
        foreach (object[] row in ConfigNumbers())
        {
            Assert.Equal(row[3], ConfigNumber((string)row[0]).GetValue(host.Config));
            Assert.Equal(row[3], ConfigNumber((string)row[0]).GetValue(reloaded));
        }
        Assert.Equal(draft.PostFilterRuleLimit, host.StoreLimits.PostFilterRules);
        Assert.Equal(draft.HiddenPostLimit, host.StoreLimits.HiddenPosts);
        Assert.Equal(draft.DeletionMarkLimit, host.StoreLimits.DeletionMarkEntries);
        Assert.Equal((long)draft.DeletionMarkFileLimitMiB * 1024 * 1024, host.StoreLimits.DeletionMarkFileBytes);
    }

    [Fact]
    public async Task HiddenGalleryCapSurvivesHostSavesUnrelatedEditAndReenablingTheLimit()
    {
        using TempDirectory directory = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false,
            DownloadPath = Path.Combine(directory.Path, "media"), GalleryFitUpscaleLimited = true,
            GalleryFitMaxUpscalePercent = 725 }.SaveConfig(directory.Path);
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        foreach (int step in new[] { 0, 1, 2 })
        {
            Config desired = host.Config.Clone();
            desired.GalleryFitUpscaleLimited = step == 2;
            if (step == 1) desired.ReaderThumbnailWidth = 365; // unrelated save while hidden
            Config candidate = ReaderSettingsEditorTests.CaptureDraft(host.Config, desired);
            await host.ApplySettingsAsync(candidate).WaitAsync(TimeSpan.FromSeconds(15));
            Config disk = Config.LoadConfig(directory.Path);
            Assert.Null(disk.LoadWarning);
            foreach (Config current in new[] { candidate, host.Config, disk })
            {
                Assert.Equal(725, current.GalleryFitMaxUpscalePercent);
                Assert.Equal(step == 2, current.GalleryFitUpscaleLimited);
                Assert.Equal(step == 0 ? Config.ReaderThumbnailWidthDefault : 365, current.ReaderThumbnailWidth);
            }
        }
    }

    [Fact]
    public async Task PostFilterLimitsReachTheLiveLeaseAtStartAndAfterSave()
    {
        using TempDirectory directory = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, PostFilterRuleLimit = 40, HiddenPostLimit = 2000,
            DownloadPath = Path.Combine(directory.Path, "media") }.SaveConfig(directory.Path);
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(40, host.StoreLimits.PostFilterRules); Assert.Equal(2000, host.StoreLimits.HiddenPosts);
        Config draft = host.Config.Clone(); draft.PostFilterRuleLimit = 30; draft.HiddenPostLimit = 1000;
        await host.ApplySettingsAsync(draft).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(30, host.StoreLimits.PostFilterRules); Assert.Equal(1000, host.StoreLimits.HiddenPosts);
    }
}
