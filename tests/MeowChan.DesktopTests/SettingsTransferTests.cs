using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SettingsBooruImportTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ImportedBooruPreferencesApplyOnlyAfterSaveAndOnlyForPresentKeys(bool enabled, bool legacy) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory downloads = new();
            Config live = new()
            {
                DownloadPath = downloads.Path, BooruPreviewPrivacy = !enabled,
                BooruMediaInfoExpanded = !enabled, BooruSourceTagsExpanded = enabled
            };
            Config source = live.Clone();
            source.BooruPreviewPrivacy = source.BooruMediaInfoExpanded = enabled;
            source.BooruSourceTagsExpanded = !enabled;
            JsonObject portable = SettingsTransfer.Export(source);
            if (legacy)
            {
                portable.Remove(nameof(Config.BooruPreviewPrivacy));
                portable.Remove(nameof(Config.BooruSourceTagsExpanded));
            }
            Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings);
            using SettingsEditor editor = new(live, candidate =>
            {
                // Session admission freezes a clone of the draft before copying it into the live profile.
                live.CopySettingsFieldsFrom(candidate.Clone());
                return Task.CompletedTask;
            }) { IsAvailable = true };
            editor.LoadPortableSettingsIntoDraft(imported);
            Assert.True(editor.HasUnsavedChanges);
            Assert.Equal((!enabled, !enabled, enabled), ReadPreferences(live));

            int saves = 0;
            editor.Saved += (_, _) => saves++;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => saves == 1 && !editor.IsBusy, "imported Booru preferences saved");
            Assert.Equal(legacy ? (!enabled, enabled, enabled) : (enabled, enabled, !enabled), ReadPreferences(live));

            live.BooruPreviewPrivacy = !live.BooruPreviewPrivacy;
            var changedInBooru = ReadPreferences(live);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => saves == 2 && !editor.IsBusy, "subsequent settings save");
            Assert.Equal(changedInBooru, ReadPreferences(live));
        });

    private static (bool, bool, bool) ReadPreferences(Config config) =>
        (config.BooruPreviewPrivacy, config.BooruMediaInfoExpanded, config.BooruSourceTagsExpanded);
}

public sealed class SettingsTransferTests
{
    [Theory]
    [InlineData(320)]
    [InlineData(560)]
    [InlineData(731)]
    [InlineData(850)]
    public void BooruDetailLimitsAndLegacyWidthRoundTripThroughSettingsTransfer(int legacy)
    {
        Config source = new() { BooruDetailTagColumnsMinimumWidth = legacy };
        foreach (Config.BooruDetailLimit limit in Config.BooruDetailLimits)
            limit.Write(source, limit.Maximum);
        Config copy = new();
        copy.CopySettingsFieldsFrom(source.Clone());
        JsonObject portable = SettingsTransfer.Export(copy);
        Config result = Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings);
        Assert.Equal(legacy, result.BooruDetailTagColumnsMinimumWidth);
        foreach (Config.BooruDetailLimit limit in Config.BooruDetailLimits)
        {
            Assert.Equal(limit.Maximum, limit.Read(result));
            portable[limit.Name] = limit.Minimum - 1;
            Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
            portable[limit.Name] = limit.Maximum;
        }
    }

    [Theory]
    [InlineData(960)]
    [InlineData(1250)]
    [InlineData(1600)]
    public void SettingsPageWidthRoundTripsAndRejectsOutOfRangeImports(int width)
    {
        Config copy = new();
        Assert.Equal(1088, copy.SettingsContentMaxWidth);
        Config source = new() { SettingsContentMaxWidth = width };
        copy.CopySettingsFieldsFrom(source.Clone());
        JsonObject portable = SettingsTransfer.Export(copy);
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings);
        Assert.Equal(width, imported.SettingsContentMaxWidth);
        foreach (int invalid in new[] { 959, 1601 })
        {
            portable[nameof(Config.SettingsContentMaxWidth)] = invalid;
            Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
        }
    }

    [Fact]
    public void MediaDockDesignLimitsRoundTripThroughASettingsDraftAndPortableJson()
    {
        Config source = new() { MediaPanelAutoWidthPercent = 47, InspectorMediaInfoWidth = 390 };
        source.MediaDockKeepActionsBelow = 224;
        source.MediaDockColumnsFrom = 1800;
        source.MediaDockAutoHeightPercent = 43;
        source.TagDock = source.TagDock with { InlineHeight = 208, MaximumStage = 620 };
        Config copy = new();
        copy.CopySettingsFieldsFrom(source.Clone());
        JsonObject portable = SettingsTransfer.Export(copy);

        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings);
        Assert.Equal(47, imported.MediaPanelAutoWidthPercent);
        Assert.Equal(224, imported.MediaDockKeepActionsBelow);
        portable[nameof(Config.MediaDockKeepActionsBelow)] = Config.MediaDockKeepActionsBelowMaximum + 1;
        Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
        portable[nameof(Config.MediaDockKeepActionsBelow)] = 224;
        Assert.Equal(1800, imported.MediaDockColumnsFrom);
        portable[nameof(Config.MediaDockColumnsFrom)] = Config.MediaDockColumnsFromMaximum + 1;
        Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
        portable[nameof(Config.MediaDockColumnsFrom)] = 1800;
        Assert.Equal(43, imported.MediaDockAutoHeightPercent);
        portable[nameof(Config.MediaDockAutoHeightPercent)] = Config.MediaDockAutoHeightPercentMaximum + 1;
        Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
        portable[nameof(Config.MediaDockAutoHeightPercent)] = 43;
        Assert.Equal(390, imported.InspectorMediaInfoWidth);
        Assert.Equal(208, imported.TagDock.InlineHeight);
        Assert.Equal(620, imported.TagDock.MaximumStage);
        portable[nameof(Config.MediaPanelAutoWidthPercent)] = Config.MediaPanelAutoWidthPercentMaximum + 1;
        Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
    }

    [Theory]
    [InlineData("19", SettingsImportError.OutOfRange, null)]
    [InlineData("20", SettingsImportError.None, 20)]
    [InlineData("50", SettingsImportError.None, 50)]
    [InlineData("51", SettingsImportError.OutOfRange, null)]
    [InlineData("\"47\"", SettingsImportError.InvalidJson, null)]
    public void StrictImportValidatesPortableMediaPanelAutoWidthPercent(string rawJsonValue, SettingsImportError expectedError, int? expectedPercent)
    {
        JsonObject portable = SettingsTransfer.Export(new Config());
        JsonNode? value = JsonNode.Parse(rawJsonValue);
        Assert.NotNull(value);
        portable[nameof(Config.MediaPanelAutoWidthPercent)] = value;

        SettingsImportResult result = SettingsTransfer.TryImport(portable.ToJsonString());

        Assert.Equal(expectedError, result.Error);
        if (expectedPercent is int percent)
        {
            Assert.True(result.IsSuccess);
            Config imported = Assert.IsType<Config>(result.Settings);
            Assert.Equal(percent, imported.MediaPanelAutoWidthPercent);
        }
        else
        {
            Assert.False(result.IsSuccess);
            Assert.Null(result.Settings);
        }
    }

    [Fact]
    public void ReaderCalendarAndThreadStripCardWidthsSurviveSettingsCopyAndTransferWithoutOverwritingStripHeight()
    {
        Config target = new() { ArchiveThreadStripHeight = 136 };
        Assert.Equal(Config.ReaderDayCalendarWidthDefault, target.ReaderDayCalendarWidth);
        Assert.Equal(Config.ArchiveThreadStripCardMinWidthDefault, target.ArchiveThreadStripCardMinWidth);

        Config draft = new()
        {
            ReaderDayCalendarWidth = 520,
            ArchiveThreadStripCardMinWidth = 280,
            ArchiveThreadStripHeight = 180
        };

        target.CopySettingsFieldsFrom(draft.Clone());

        Assert.Equal(520, target.ReaderDayCalendarWidth);
        Assert.Equal(280, target.ArchiveThreadStripCardMinWidth);
        Assert.Equal(136, target.ArchiveThreadStripHeight);

        JsonObject portable = SettingsTransfer.Export(target);
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings);

        Assert.Equal(520, imported.ReaderDayCalendarWidth);
        Assert.Equal(280, imported.ArchiveThreadStripCardMinWidth);
        Assert.Equal(136, imported.ArchiveThreadStripHeight);
    }

    private static readonly string[] ExcludedKeys =
    [
        nameof(Config.BooruNewSearchTarget),
        nameof(Config.WindowWidth), nameof(Config.WindowHeight), nameof(Config.WindowPositionX), nameof(Config.WindowPositionY),
        nameof(Config.WindowMaximized), nameof(Config.FirstRunSetupPending), nameof(Config.FirstRunSetupVersion),
        nameof(Config.BooruViewerPlacement),
        nameof(Config.WorkViewNoticePending), nameof(Config.WhatsNewSeenVersion), nameof(Config.SourceMediaIntegrityPermissions), nameof(Config.DownloadsPaused),
        nameof(Config.BooruMd5BatchEnabled),
        nameof(Config.LastExportDirectory), nameof(Config.GalleryFrameDirectory), nameof(Config.GalleryContextOpen),
        nameof(Config.LastInspectorTab), nameof(Config.LastWatcherInspectorTab), nameof(Config.DownloadsOpeningPostExpanded),
        nameof(Config.InspectorStageRightPercent), nameof(Config.InspectorStageBottomPercent),
        nameof(Config.InspectorStageBottomPercentManual),
        nameof(Config.InspectorStageStackedPercent), nameof(Config.InspectorPostsStageStackedPercent),
        nameof(Config.GalleryThreadDockExpanded),
        nameof(Config.ArchiveBridgeHintSeen),
        nameof(Config.StatusPageSegment),
        nameof(Config.LastWorkspacePage),
        nameof(Config.LastTaglineVersion),
        nameof(Config.HeaderTaglineHistory),
    ];

    [Fact]
    public void RetiredColumnsWidthDisappearsWhenAnOldProfileIsSaved()
    {
        const string oldProfile = """{"SettingsColumnsWidth":1640,"Language":"de","FuturePreference":{"value":3}}""";
        Config loaded = JsonSerializer.Deserialize(oldProfile, ConfigJsonContext.Default.Config)!;
        JsonObject saved = JsonSerializer.SerializeToNode(loaded.Clone(), ConfigJsonContext.Default.Config)!.AsObject();
        Assert.Null(saved["SettingsColumnsWidth"]);
        Assert.Equal("de", saved["Language"]!.GetValue<string>());
        Assert.Equal(3, saved["FuturePreference"]!["value"]!.GetValue<int>());
        JsonObject exported = SettingsTransfer.Export(loaded);
        Assert.Null(exported["SettingsColumnsWidth"]);
        Assert.Null(exported["FuturePreference"]);
        Assert.Equal("de", exported["Language"]!.GetValue<string>());
    }

    [Fact]
    public void LargeReaderThreadListChoiceSurvivesTransferIndependentlyOfArchive()
    {
        Config source = new()
        {
            ReaderLargeThreadListShown = true, ArchiveThreadListHidden = false,
            ArchiveThreadListEdge = ThreadListEdge.Top, ArchiveThreadStripHeight = 144,
            MediaTileCrop = true, InspectorStageStackedPercent = 61, InspectorPostsStageStackedPercent = 55,
            MediaSections = new() { TagsExpanded = false, InfoVisible = true, OpenSection = Desktop.Controls.MediaInfoSectionKind.File },
            ReaderSections = new() { PictureWidth = 350 },
            ArchiveSections = new() { PostExpanded = false }, GallerySections = new() { FileExpanded = false },
            DownloadPostSections = new() { FileExpanded = false }, DownloadMediaSections = new() { PictureWidth = 430 }
        };
        Config copy = new();
        copy.CopyFrom(source.Clone());
        var result = SettingsTransfer.TryImport(SettingsTransfer.Export(copy, "1.2.0").ToJsonString());
        Config imported = Assert.IsType<Config>(result.Settings);
        Assert.True(imported.ReaderLargeThreadListShown);
        Assert.False(imported.ArchiveThreadListHidden);
        Assert.Equal(ThreadListEdge.Top, imported.ArchiveThreadListEdge);
        Assert.Equal(144, imported.ArchiveThreadStripHeight);
        Assert.True(imported.MediaTileCrop);
        Assert.Equal(Config.InspectorStageStackedPercentDefault, imported.InspectorStageStackedPercent);
        Assert.Equal(Config.InspectorPostsStageStackedPercentDefault, imported.InspectorPostsStageStackedPercent);
        Assert.Equal(source.MediaSections, imported.MediaSections);
        Assert.Equal(source.ReaderSections, imported.ReaderSections);
        Assert.Equal(source.ArchiveSections, imported.ArchiveSections);
        Assert.Equal(source.GallerySections, imported.GallerySections);
        Assert.Equal(source.DownloadPostSections, imported.DownloadPostSections);
        Assert.Equal(source.DownloadMediaSections, imported.DownloadMediaSections);
    }

    [Fact]
    public void HttpDeadlinesKeepLegacyDefaultsAndSurviveTheSettingsDraftAndExport()
    {
        Config source = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal((10, 60, 30), (source.HttpHeaderDeadlineSeconds, source.HttpOverallDeadlineSeconds, source.HttpBodyIdleDeadlineSeconds));

        Config draft = source.Clone();
        draft.HttpHeaderDeadlineSeconds = 30;
        draft.HttpOverallDeadlineSeconds = 90;
        draft.HttpBodyIdleDeadlineSeconds = 45;
        Config saved = new();
        saved.CopySettingsFieldsFrom(draft.Clone());
        source.CopyFrom(saved);
        Config restored = SettingsTransfer.Export(source, "1.2.0").Deserialize(ConfigJsonContext.Default.Config)!;
        Assert.Equal((30, 90, 45), (restored.HttpHeaderDeadlineSeconds, restored.HttpOverallDeadlineSeconds, restored.HttpBodyIdleDeadlineSeconds));
    }

    [Fact]
    public void HttpDeadlinesClampStoredValuesButRejectInvalidDrafts()
    {
        Config stored = JsonSerializer.Deserialize("""
            { "HttpHeaderDeadlineSeconds": 0, "HttpOverallDeadlineSeconds": 601, "HttpBodyIdleDeadlineSeconds": 301 }
            """, ConfigJsonContext.Default.Config)!;
        Assert.Equal((1, 600, 300), (stored.HttpHeaderDeadlineSeconds, stored.HttpOverallDeadlineSeconds, stored.HttpBodyIdleDeadlineSeconds));

        stored.HttpHeaderDeadlineSeconds = 0;
        Assert.Equal(nameof(Config.HttpHeaderDeadlineSeconds), Assert.Throws<System.ArgumentOutOfRangeException>(stored.Validate).ParamName);
    }

    [Fact]
    public void ImportDropsOldBottomDockPreferencesAndKeepsTheDetailsWidth()
    {
        SettingsImportResult imported = SettingsTransfer.TryImport("""
            {
                "DownloadsInspectorDockWidth": 480,
                "InspectorHeaderPercent": 45,
                "DownloadsPreviewDockHeight": 424,
                "ThreadPreviewPlacement": "Bottom",
                "InspectorStartupTab": "Media",
                "LastInspectorTab": "Posts",
                "BottomDockDefaultHeight": 360,
                "BottomDockMinHeight": 150,
                "BottomDockMaxHeightPercent": 55,
                "GalleryMinPictureHeight": 300,
                "BottomDockViews": { "Archive": { "Mode": "Pinned", "Height": 360, "TabId": "posts" } }
            }
            """);

        Assert.True(imported.IsSuccess);
        JsonObject export = SettingsTransfer.Export(Assert.IsType<Config>(imported.Settings), "1.2.0");
        Assert.Equal(480, export[nameof(Config.DownloadsInspectorDockWidth)]!.GetValue<double>());
        Assert.Equal("Bottom", export[nameof(Config.ThreadPreviewPlacement)]!.GetValue<string>());
        Assert.Equal("Media", export[nameof(Config.InspectorStartupTab)]!.GetValue<string>());
        Assert.Equal(140, export[nameof(Config.InspectorTileMinimumEdge)]!.GetValue<int>());
        Assert.Equal(260, export[nameof(Config.InspectorTileMaximumEdge)]!.GetValue<int>());
        Assert.False(export.ContainsKey(nameof(Config.LastInspectorTab)));
        foreach (string key in new[] { "BottomDockViews", "BottomDockDefaultHeight", "BottomDockMinHeight",
            "BottomDockMaxHeightPercent", "GalleryMinPictureHeight", "InspectorHeaderPercent", "DownloadsPreviewDockHeight" })
            Assert.False(export.ContainsKey(key), key);
    }

    [Fact]
    public void PortableSettingsRoundTripPreservesAllSixThemeLimits()
    {
        Config source = new()
        {
            ThemeManifestKiB = 16,
            ThemeTokenEntries = 64,
            ThemePackMiB = 2,
            ThemeFontsMiB = 1,
            ThemeFontFileKiB = 512,
            ThemeFontFiles = 2,
        };
        Config defaults = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        var limits = new ThemePackageLimits(16, 64, 2, 1, 512, 2);
        Assert.NotEqual(defaults.ThemeManifestKiB, limits.ManifestKiB);
        Assert.NotEqual(defaults.ThemeTokenEntries, limits.TokenEntries);
        Assert.NotEqual(defaults.ThemePackMiB, limits.PackMiB);
        Assert.NotEqual(defaults.ThemeFontsMiB, limits.FontsMiB);
        Assert.NotEqual(defaults.ThemeFontFileKiB, limits.FontFileKiB);
        Assert.NotEqual(defaults.ThemeFontFiles, limits.FontFiles);

        JsonObject export = SettingsTransfer.Export(source, "1.2.0");
        Config restored = export.Deserialize(ConfigJsonContext.Default.Config)!;

        Assert.Equal(limits, restored.ThemeLimits);
    }

    [Fact]
    public void SidebarPreviewPixelLimitSurvivesCloneCopyAndPortableJson()
    {
        Config source = new() { SidebarPreviewMaximumPixels = 2_000_123 };
        Config copy = new();
        copy.CopyFrom(source.Clone());
        Config restored = JsonSerializer.Deserialize(SettingsTransfer.Export(copy, "1.1.2").ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal(2_000_123, restored.SidebarPreviewMaximumPixels);
    }

    [Theory]
    [InlineData(" oled ", "Dark")]
    [InlineData("OLED", "Dark")]
    [InlineData("light", "Light")]
    [InlineData("sepia", "Sepia")]
    [InlineData("Dark", "Dark")]
    [InlineData("DarkSoft", "DarkSoft")]
    [InlineData("classicdark", "Dark")]
    [InlineData("ClassicLight", "Light")]
    [InlineData("system", "System")]
    public void ColorPreferencesSurviveProfileLoadCloneSettingsCopyAndPortableJson(string storedTheme, string expectedTheme)
    {
        string profile = $$"""
            { "Theme": "{{storedTheme}}", "FollowSystemAccent": true, "ReaderColorScheme": "yotsuba b", "ThemeOverrides": { "Dark": { "Workspace.Accent": "#4CC38A" } } }
            """;
        using TempDirectory folder = new();
        File.WriteAllText(Path.Combine(folder.Path, "settings.json"), profile);
        Assert.Equal(expectedTheme, Config.ReadStartupAppearance(folder.Path).Theme);
        Config source = Config.LoadConfig(folder.Path);
        var import = SettingsTransfer.TryImport(profile);
        Assert.Equal(SettingsImportError.None, import.Error);
        Assert.Equal(expectedTheme, import.Settings!.Theme);
        Config restored = JsonSerializer.Deserialize(SettingsTransfer.Export(source.Clone(), "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;
        Config copy = new();
        // A portable snapshot has no editing baseline. Copying an unchanged draft would keep the destination's Reader palette.
        copy.CopySettingsFieldsFrom(restored);
        Assert.Equal(expectedTheme, copy.Theme);
        Assert.True(copy.FollowSystemAccent);
        Assert.Equal("#4CC38A", copy.ThemeOverrides.Dark["Workspace.Accent"]);
        Assert.Equal("Yotsuba B", copy.ReaderColorScheme);
        Assert.Equal("AppTheme", new Config { ReaderColorScheme = "unknown" }.ReaderColorScheme);
    }

    [Fact]
    public void ExportAddsSchemaAndProducerAndExcludesProfileLocalState()
    {
        Config source = new()
        {
            SchemaVersion = 1,
            WindowWidth = 1910,
            WindowHeight = 1080,
            WindowPositionX = 17,
            WindowPositionY = 29,
            WindowMaximized = true,
            BooruViewerPlacement = "1280 720 20 30",
            FirstRunSetupPending = true,
            FirstRunSetupVersion = 1,
            WorkViewNoticePending = true,
            BooruMd5BatchEnabled = true,
            SourceMediaIntegrityPermissions = new()
            {
                [SourceMediaIntegrityPermission.CreateKey("owner", "source")] =
                    new SourceMediaIntegrityPermission("owner", "source", true, 4),
            },
            DownloadsPaused = true,
            LastExportDirectory = "/tmp/last-export",
            GalleryFrameDirectory = "/tmp/frames",
            GalleryContextOpen = true,
            ArchiveBridgeHintSeen = true,
            StatusPageSegment = Config.StatusPageSegmentDiagnostics,
        };

        JsonObject export = SettingsTransfer.Export(source, " 1.1.0+build.42 ");

        Assert.Equal(1, export[nameof(Config.SchemaVersion)]!.GetValue<int>());
        Assert.Equal("MeowChan 1.1.0", export["ExportedBy"]!.GetValue<string>());
        foreach (string key in ExcludedKeys)
            Assert.False(export.ContainsKey(key), $"{key} must not be portable");
        Assert.Equal("1280 720 20 30", Serialize(source)[nameof(Config.BooruViewerPlacement)]!.GetValue<string>());
        Assert.True(export.ContainsKey(nameof(Config.QuickTagSuggestionCount)), "TP5 settings must remain exportable");
        Assert.True(export.ContainsKey(nameof(Config.QuickTagMarkedMediaLimit)), "TP5 settings must remain exportable");
    }

    [Fact]
    public void ExportRoundTripsThroughExistingConfigSerializerWithoutImportFeatures()
    {
        Config source = new()
        {
            DownloadPath = "/tmp/Übertragung/猫",
            RecheckTimer = 173,
            SaveUrlsOnExit = false,
            Theme = "Light",
            Language = "de",
            StatsHeaderGraph = "SideBySide",
            StatsHeaderIcons = true,
            ArchiveTagFilterTagsPerList = 71,
            UrlTextExportLimitMiB = 17,
            BoardSuggestionMinThreads = 4,
            BoardSuggestionLimit = 8,
            BoardSuggestionScanThreads = 2_000,
            SlashTagSuggestionCount = 13,
            ShrinkWindowForBarebones = false,
            VideoScrubCacheLimitMiB = 96,
            QuickTagSuggestionCount = 18,
            QuickTagRecentCount = 0,
            QuickTagUndoDepth = 37,
            QuickTagNeighbourScan = 777,
            QuickTagFilenameTokens = 12,
            QuickTagSourceTagsPerMedium = 91,
            QuickTagMarkedMediaLimit = 3210,
            PluginEditorExecutable = "编辑器/猫.exe",
            PluginEditorArguments = ["{file}", "日本語"],
        };
        source.GetLayoutProfile("Advanced").ReadingFontSize = "Large";

        JsonObject export = SettingsTransfer.Export(source, "1.1.0");
        Config restored = JsonSerializer.Deserialize(export.ToJsonString(), ConfigJsonContext.Default.Config)!;

        restored.Validate();
        Assert.Equal(source.DownloadPath, restored.DownloadPath);
        Assert.Equal(source.RecheckTimer, restored.RecheckTimer);
        Assert.Equal(source.SaveUrlsOnExit, restored.SaveUrlsOnExit);
        Assert.Equal(source.Theme, restored.Theme);
        Assert.Equal(source.Language, restored.Language);
        Assert.Equal(source.StatsHeaderGraph, restored.StatsHeaderGraph);
        Assert.Equal(source.StatsHeaderIcons, restored.StatsHeaderIcons);
        Assert.Equal(source.ArchiveTagFilterTagsPerList, restored.ArchiveTagFilterTagsPerList);
        Assert.Equal(source.UrlTextExportLimitMiB, restored.UrlTextExportLimitMiB);
        Assert.Equal(source.BoardSuggestionMinThreads, restored.BoardSuggestionMinThreads);
        Assert.Equal(source.BoardSuggestionLimit, restored.BoardSuggestionLimit);
        Assert.Equal(source.BoardSuggestionScanThreads, restored.BoardSuggestionScanThreads);
        Assert.Equal(source.SlashTagSuggestionCount, restored.SlashTagSuggestionCount);
        Assert.Equal(source.ShrinkWindowForBarebones, restored.ShrinkWindowForBarebones);
        Assert.Equal(source.VideoScrubCacheLimitMiB, restored.VideoScrubCacheLimitMiB);
        Assert.Equal(source.QuickTagSuggestionCount, restored.QuickTagSuggestionCount);
        Assert.Equal(source.QuickTagRecentCount, restored.QuickTagRecentCount);
        Assert.Equal(source.QuickTagUndoDepth, restored.QuickTagUndoDepth);
        Assert.Equal(source.QuickTagNeighbourScan, restored.QuickTagNeighbourScan);
        Assert.Equal(source.QuickTagFilenameTokens, restored.QuickTagFilenameTokens);
        Assert.Equal(source.QuickTagSourceTagsPerMedium, restored.QuickTagSourceTagsPerMedium);
        Assert.Equal(source.QuickTagMarkedMediaLimit, restored.QuickTagMarkedMediaLimit);
        Assert.Equal(source.PluginEditorExecutable, restored.PluginEditorExecutable);
        Assert.Equal(source.PluginEditorArguments, restored.PluginEditorArguments);
        Assert.Equal("Large", restored.GetLayoutProfile("Advanced").ReadingFontSize);
        Assert.False(restored.GalleryContextOpen);
        Assert.False(restored.ArchiveBridgeHintSeen);
    }

    [Fact]
    public void PortableMascotPreferencesSurviveStrictImport()
    {
        Config source = new()
        {
            MascotMode = Config.MascotModeHidden,
            MascotFileLimitKiB = 1536,
            MascotSourceEdgePx = 768,
            MascotLicense = "CC BY 4.0"
        };
        JsonObject export = SettingsTransfer.Export(source);
        Assert.All(new[] { nameof(Config.MascotMode), nameof(Config.MascotFileLimitKiB), nameof(Config.MascotSourceEdgePx), nameof(Config.MascotLicense) },
            key => Assert.True(export.ContainsKey(key), key));

        SettingsImportResult result = SettingsTransfer.TryImport(export.ToJsonString());
        Assert.Equal(SettingsImportError.None, result.Error);
        Config restored = Assert.IsType<Config>(result.Settings);
        Assert.Equal(source.MascotMode, restored.MascotMode);
        Assert.Equal(source.MascotFileLimitKiB, restored.MascotFileLimitKiB);
        Assert.Equal(source.MascotSourceEdgePx, restored.MascotSourceEdgePx);
        Assert.Equal(source.MascotLicense, restored.MascotLicense);
    }

    [Theory]
    [InlineData(nameof(Config.GalleryThreadDockHeight), Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum)]
    [InlineData(nameof(Config.BooruGalleryDockHeight), Config.BooruGalleryDockHeightMinimum, Config.BooruGalleryDockHeightMaximum)]
    [InlineData(nameof(Config.MascotFileLimitKiB), Config.MascotFileLimitKiBMinimum, Config.MascotFileLimitKiBMaximum)]
    [InlineData(nameof(Config.MascotSourceEdgePx), Config.MascotSourceEdgePxMinimum, Config.MascotSourceEdgePxMaximum)]
    [InlineData(nameof(Config.ViewerBackdropCacheEntries), Config.ViewerBackdropCacheEntriesMinimum, Config.ViewerBackdropCacheEntriesMaximum)]
    [InlineData(nameof(Config.ViewerBackdropIntensityPercent), Config.ViewerBackdropIntensityPercentMinimum, Config.ViewerBackdropIntensityPercentMaximum)]
    [InlineData(nameof(Config.WindowMaterialOpacity), WindowMaterialPreferences.OpacityMinimum, WindowMaterialPreferences.OpacityMaximum)]
    [InlineData(nameof(Config.WindowMaterialRestoreDelayMs), WindowMaterialPreferences.RestoreDelayMinimum, WindowMaterialPreferences.RestoreDelayMaximum)]
    [InlineData(nameof(Config.PageHeaderTitleMinWidth), Config.PageHeaderTitleMinWidthMinimum, Config.PageHeaderTitleMinWidthMaximum)]
    [InlineData(nameof(Config.WorkspacePageSaveDelayMs), Config.WorkspacePageSaveDelayMsMinimum, Config.WorkspacePageSaveDelayMsMaximum)]
    [InlineData(nameof(Config.WorkspacePageSaveMaxAgeMs), Config.WorkspacePageSaveMaxAgeMsMinimum, Config.WorkspacePageSaveMaxAgeMsMaximum)]
    public void StrictImportValidatesTheRawNumberAtBothBounds(string key, int minimum, int maximum)
    {
        SettingsImportResult Import(int value) => SettingsTransfer.TryImport(
            new JsonObject { [nameof(Config.SchemaVersion)] = 1, [key] = value }.ToJsonString());

        Assert.Equal(SettingsImportError.OutOfRange, Import(minimum - 1).Error);
        Assert.Equal(SettingsImportError.OutOfRange, Import(maximum + 1).Error);
        Assert.Equal(minimum, Serialize(Assert.IsType<Config>(Import(minimum).Settings))[key]!.GetValue<int>());
        Assert.Equal(maximum, Serialize(Assert.IsType<Config>(Import(maximum).Settings))[key]!.GetValue<int>());
    }

    [Fact]
    public void CopyingSettingsPreservesTheStoredPageHeaderWidthForExistingProfiles()
    {
        Config source = new() { PageHeaderTitleMinWidth = Config.PageHeaderTitleMinWidthMaximum + 1 };
        Config copied = new();
        Config applied = new();

        copied.CopyFrom(source);
        applied.CopySettingsFieldsFrom(source.Clone());

        Assert.Equal(source.PageHeaderTitleMinWidth, copied.PageHeaderTitleMinWidth);
        Assert.Equal(source.PageHeaderTitleMinWidth, applied.PageHeaderTitleMinWidth);
    }

    [Fact]
    public void ExportLeavesSerializedConfigBytesUnchanged()
    {
        Config source = new() { WorkspaceMode = "Advanced", QuickTagUndoDepth = 37 };
        foreach (string mode in new[] { "Barebones", "Simple", "Advanced" })
            source.LayoutProfiles[mode] = new PresentationProfile { ReadingFontSize = "Large" };
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(source, ConfigJsonContext.Default.Config);

        _ = SettingsTransfer.Export(source, "1.1.0");

        byte[] after = JsonSerializer.SerializeToUtf8Bytes(source, ConfigJsonContext.Default.Config);
        Assert.Equal(before, after);
    }

    [Fact]
    public void NullSourceIsRejectedAndDefaultVersionHasProducerPrefix()
    {
        Assert.Throws<ArgumentNullException>(() => SettingsTransfer.Export(null!));
        JsonObject export = SettingsTransfer.Export(new Config());
        Assert.StartsWith("MeowChan ", export["ExportedBy"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(0)] // No profiles; serialization must not create the active entry on source.
    [InlineData(1)] // Only an inactive profile.
    [InlineData(2)] // Active and inactive profiles.
    [InlineData(3)] // Also retain an unfamiliar profile key verbatim.
    public void ExportPreservesLayoutReferencesContentsAndDictionaryVersion(int profileCount)
    {
        Config source = CreateSourceWithLayouts(profileCount);
        Dictionary<string, PresentationProfile> profiles = source.LayoutProfiles;
        KeyValuePair<string, PresentationProfile>[] before = profiles.ToArray();
        var columnsBefore = before.ToDictionary(pair => pair.Key, pair =>
            (pair.Value.ColumnWidths, pair.Value.ColumnVisibility, pair.Value.ColumnOrder));
        using IEnumerator<KeyValuePair<string, PresentationProfile>> enumerator = profiles.GetEnumerator();

        JsonObject first = SettingsTransfer.Export(source, "1.1.0");
        JsonObject second = SettingsTransfer.Export(source, "1.1.0");

        Assert.Same(profiles, source.LayoutProfiles);
        Assert.Equal(before.Select(pair => pair.Key), profiles.Keys);
        foreach ((string name, PresentationProfile profile) in before)
        {
            Assert.Same(profile, profiles[name]);
            Assert.Same(columnsBefore[name].ColumnWidths, profile.ColumnWidths);
            Assert.Same(columnsBefore[name].ColumnVisibility, profile.ColumnVisibility);
            Assert.Same(columnsBefore[name].ColumnOrder, profile.ColumnOrder);
            Assert.Equal("Large", profile.ReadingFontSize);
            Assert.Equal(271, profile.ColumnWidths["Title"]);
            Assert.True(profile.ColumnVisibility["Title"]);
            Assert.Equal(2, profile.ColumnOrder["Title"]);
        }
        // Equal bytes alone miss Clear/reinsert: an already acquired enumerator detects version changes,
        // even when the original dictionary was empty or all entries were restored to the same references.
        foreach (KeyValuePair<string, PresentationProfile> pair in before)
        {
            Assert.True(enumerator.MoveNext());
            Assert.Equal(pair, enumerator.Current);
        }
        Assert.False(enumerator.MoveNext());
        Assert.True(JsonNode.DeepEquals(first, second));
        Assert.True(source.GalleryContextOpen);
        Assert.Equal("Advanced", source.WorkspaceMode);
        Assert.Equal("Large", source.SettingsBaselineReadingFontSize);
        Assert.Null(source.SettingsBaselineProfiles);
        Assert.NotNull(first[nameof(Config.LayoutProfiles)]!["Advanced"]);
        Assert.Equal(profileCount >= 2, profiles.ContainsKey("Advanced"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EmptyAndExistingLayoutProfilesRoundTripWithLegacyAliases(int profileCount)
    {
        Config source = CreateSourceWithLayouts(profileCount);

        JsonObject export = SettingsTransfer.Export(source, "1.1.0-rc.1+build42");
        Config restored = JsonSerializer.Deserialize(export.ToJsonString(), ConfigJsonContext.Default.Config)!;

        restored.Validate();
        Assert.Equal("MeowChan 1.1.0-rc.1", export["ExportedBy"]!.GetValue<string>());
        Assert.Equal("Advanced", restored.WorkspaceMode);
        Assert.Equal(profileCount, source.LayoutProfiles.Count);
        PresentationProfile active = restored.GetLayoutProfile("Advanced");
        Assert.Equal(profileCount >= 2 ? "Large" : "Normal", active.ReadingFontSize);
        Assert.Equal(active.ReadingFontSize, restored.ReadingFontSize);
        Assert.Equal(active.CompactDensity, restored.CompactDensity);
        Assert.Equal(active.ArchiveMediaTiles, restored.ArchiveMediaTiles);
        Assert.Equal(active.ArchiveThreadLayout, restored.ArchiveThreadLayout);
        Assert.Equal(active.ArchiveSplitWidth, restored.ArchiveSplitWidth);
        Assert.Same(active.ColumnWidths, restored.ColumnWidths);
        Assert.Same(active.ColumnVisibility, restored.ColumnVisibility);
        Assert.Same(active.ColumnOrder, restored.ColumnOrder);
        foreach ((string name, PresentationProfile profile) in source.LayoutProfiles)
        {
            PresentationProfile copy = restored.LayoutProfiles[name];
            Assert.NotSame(profile, copy);
            Assert.Equal(profile.ReadingFontSize, copy.ReadingFontSize);
            Assert.Equal(profile.ColumnWidths, copy.ColumnWidths);
            Assert.Equal(profile.ColumnVisibility, copy.ColumnVisibility);
            Assert.Equal(profile.ColumnOrder, copy.ColumnOrder);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SerializationBoundaryUsesDetachedValuesAndNeverMutatesSource(int profileCount)
    {
        Config source = CreateSourceWithLayouts(profileCount);
        source.PluginEditorArguments = ["{file}", "猫"];
        source.ShortcutBindings = new ShortcutBindingsSection().WithSingleKeyShortcuts(false);
        source.SourceMediaIntegrityPermissions["consent-canary"] =
            new SourceMediaIntegrityPermission("private-owner", "private-source", true, 9);
        source.LastExportDirectory = "last-directory-canary";
        string[] arguments = source.PluginEditorArguments;
        ShortcutBindingsSection shortcuts = source.ShortcutBindings;
        Dictionary<string, PresentationProfile> profiles = source.LayoutProfiles;
        KeyValuePair<string, PresentationProfile>[] before = profiles.ToArray();
        using IEnumerator<KeyValuePair<string, PresentationProfile>> enumerator = profiles.GetEnumerator();
        bool visited = false;

        JsonObject export = SettingsTransfer.Export(source, "1.1.0", snapshot =>
        {
            visited = true;
            Assert.NotSame(source, snapshot);
            Assert.NotSame(profiles, snapshot.LayoutProfiles);
            Assert.NotSame(arguments, snapshot.PluginEditorArguments);
            Assert.NotSame(shortcuts, snapshot.ShortcutBindings);
            Assert.Empty(snapshot.SourceMediaIntegrityPermissions);
            Assert.Empty(snapshot.LastExportDirectory);
            Assert.False(snapshot.GalleryContextOpen);
            Assert.Null(snapshot.SettingsBaselineReadingFontSize);
            foreach ((string name, PresentationProfile profile) in before)
            {
                PresentationProfile copy = snapshot.LayoutProfiles[name];
                Assert.NotSame(profile, copy);
                Assert.NotSame(profile.ColumnWidths, copy.ColumnWidths);
                Assert.NotSame(profile.ColumnVisibility, copy.ColumnVisibility);
                Assert.NotSame(profile.ColumnOrder, copy.ColumnOrder);
                copy.ColumnWidths["Title"] = 999;
                copy.ColumnVisibility["Title"] = false;
                copy.ColumnOrder["Title"] = 9;
                copy.ReadingFontSize = "Small";
            }
            snapshot.PluginEditorArguments[1] = "snapshot-only";
            JsonObject result = Serialize(snapshot); // Compatibility getters may now materialize a profile, locally.

            Assert.Equal(before.Select(pair => pair.Key), source.LayoutProfiles.Keys);
            Assert.Equal("猫", source.PluginEditorArguments[1]);
            foreach ((string name, PresentationProfile profile) in before)
            {
                Assert.Same(profile, source.LayoutProfiles[name]);
                Assert.Equal("Large", profile.ReadingFontSize);
                Assert.Equal(271, profile.ColumnWidths["Title"]);
                Assert.True(profile.ColumnVisibility["Title"]);
                Assert.Equal(2, profile.ColumnOrder["Title"]);
            }
            // A reentrant export during serialization also sees only the unmodified original.
            Assert.Equal(profileCount + (profileCount < 2 ? 1 : 0),
                SettingsTransfer.Export(source, "1.1.0")[nameof(Config.LayoutProfiles)]!.AsObject().Count);
            return result;
        });

        Assert.True(visited);
        Assert.Same(profiles, source.LayoutProfiles);
        Assert.Same(arguments, source.PluginEditorArguments);
        Assert.Same(shortcuts, source.ShortcutBindings);
        Assert.False(shortcuts.SingleKeyShortcuts);
        Assert.Single(source.SourceMediaIntegrityPermissions);
        Assert.DoesNotContain("canary", export.ToJsonString(), StringComparison.Ordinal);
        foreach (KeyValuePair<string, PresentationProfile> pair in before)
        {
            Assert.True(enumerator.MoveNext());
            Assert.Equal(pair, enumerator.Current);
        }
        Assert.False(enumerator.MoveNext());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SerializerFailureAfterReadingCompatibilityGettersLeavesOriginalUntouched(int profileCount)
    {
        Config source = CreateSourceWithLayouts(profileCount);
        Dictionary<string, PresentationProfile> profiles = source.LayoutProfiles;
        KeyValuePair<string, PresentationProfile>[] before = profiles.ToArray();
        using IEnumerator<KeyValuePair<string, PresentationProfile>> enumerator = profiles.GetEnumerator();
        JsonException failure = new("synthetic serializer failure");

        JsonException actual = Assert.Throws<JsonException>(() => SettingsTransfer.Export(source, "1.1.0", snapshot =>
        {
            _ = Serialize(snapshot);
            Assert.Equal(before.Select(pair => pair.Key), source.LayoutProfiles.Keys);
            throw failure;
        }));

        Assert.Same(failure, actual);
        Assert.Same(profiles, source.LayoutProfiles);
        Assert.Equal(before.Select(pair => pair.Key), source.LayoutProfiles.Keys);
        foreach ((string name, PresentationProfile profile) in before)
        {
            Assert.Same(profile, source.LayoutProfiles[name]);
            Assert.True(enumerator.MoveNext());
        }
        Assert.False(enumerator.MoveNext());
        Assert.True(source.GalleryContextOpen);
    }

    [Fact]
    public void RealSerializerFailureOnNonFiniteColumnWidthDoesNotReinsertOriginalProfiles()
    {
        Config source = CreateSourceWithLayouts(1); // Active profile is absent when serialization begins.
        PresentationProfile original = source.LayoutProfiles["Simple"];
        Dictionary<string, double> widths = original.ColumnWidths;
        widths["Title"] = double.NaN;
        using IEnumerator<KeyValuePair<string, PresentationProfile>> enumerator = source.LayoutProfiles.GetEnumerator();

        Assert.Throws<ArgumentException>(() => SettingsTransfer.Export(source, "1.1.0"));

        Assert.Single(source.LayoutProfiles);
        Assert.Same(original, source.LayoutProfiles["Simple"]);
        Assert.Same(widths, original.ColumnWidths);
        Assert.True(double.IsNaN(widths["Title"]));
        Assert.False(source.LayoutProfiles.ContainsKey("Advanced"));
        Assert.True(enumerator.MoveNext());
        Assert.Same(original, enumerator.Current.Value);
        Assert.False(enumerator.MoveNext());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1.1.0\ninvalid")]
    [InlineData("1.1.0/private")]
    public void InvalidProductVersionIsRejectedBeforeSnapshotOrSerialization(string version)
    {
        Config source = new();
        using IEnumerator<KeyValuePair<string, PresentationProfile>> enumerator = source.LayoutProfiles.GetEnumerator();

        Assert.Throws<ArgumentException>(() => SettingsTransfer.Export(source, version, _ =>
            throw new InvalidOperationException("Serialization must not be called")));

        Assert.Empty(source.LayoutProfiles);
        Assert.False(enumerator.MoveNext());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PortablePostAndInspectorPreferencesSurviveStrictImport(bool throughUiSnapshot, bool enabled)
    {
        Config source = new()
        {
            MediaSidebarPostExpanded = enabled,
            InspectorSplitFacts = enabled,
        };
        Config input = throughUiSnapshot ? SettingsExportUi.CaptureSavedSnapshot(source) : source;
        JsonObject export = SettingsTransfer.Export(input);

        Assert.Equal(enabled, export[nameof(Config.MediaSidebarPostExpanded)]!.GetValue<bool>());
        Assert.Equal(enabled, export[nameof(Config.InspectorSplitFacts)]!.GetValue<bool>());
        SettingsImportResult result = SettingsTransfer.TryImport(export.ToJsonString());
        Assert.Equal(SettingsImportError.None, result.Error);
        Config imported = Assert.IsType<Config>(result.Settings);
        Assert.Equal(enabled, imported.MediaSidebarPostExpanded);
        Assert.Equal(enabled, imported.InspectorSplitFacts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportCopiesEveryPortableSerializedValueIncludingAllNumericAndBooleanSettings(bool throughUiSnapshot)
    {
        Config source = CreateSourceWithLayouts(3);
        // Use the existing public serialization metadata in this test only. Non-default values detect
        // omissions in the explicit snapshot when Config gains a new limit or switch.
        foreach (var property in ConfigJsonContext.Default.Config.Properties)
        {
            if (ExcludedKeys.Contains(property.Name) || property.Name == nameof(Config.SchemaVersion) ||
                property.Get is not { } get || property.Set is not { } set) continue;
            object? current = get(source);
            if (current is bool boolean) set(source, !boolean);
            else if (current is int integer) set(source, integer + 1);
            else if (current is long number) set(source, number + 1L);
            else if (current is double width) set(source, width + 1d);
        }
        source.SchemaVersion = 7; // Export preserves the schema marker rather than validating or rewriting it.
        source.Theme = "Light";
        source.ThemeOverrides = MeowChan.Desktop.Theming.ThemeColorOverrides.Create([new("Workspace.Accent", "#1D5E3A")], [new("Workspace.Panel", "#232A3A")]);
        source.Animations = "Off";
        source.Language = "de";
        source.ReaderDateStyle = "Long";
        source.ReaderSpoilers = "Always";
        source.ReaderPostWidth = "Column";
        source.MediaSort = "Name";
        source.MediaSortDirection = "Reversed";
        source.StatsHeaderGraph = "SideBySide";
        source.GalleryPlaybackMode = "Slideshow";
        source.GalleryFitMode = "Width";
        source.GallerySlideshowVideoRule = "RepeatTimes";
        source.BooruGalleryDockView = BooruGalleryDockView.List;
        source.DownloadPath = "/tmp/portable/猫";
        source.PluginEditorExecutable = "editor-canary";
        source.PluginEditorArguments = ["{file}", "--猫"];
        source.ShortcutBindings = new ShortcutBindingsSection().WithSingleKeyShortcuts(false);
        // These aliases must not be coupled by Config.Clone/Validate during export.
        source.GalleryOverlayControls = false;
        source.GalleryAutoHideControls = true;
        source.SourceMediaIntegrityPermissions["excluded-consent"] =
            new SourceMediaIntegrityPermission("sensitive-owner", "sensitive-source", true, 42);
        source.BooruMd5BatchEnabled = true;
        source.LastExportDirectory = "sensitive-last-directory";
        source.GalleryFrameDirectory = "sensitive-frame-directory";
        source.GalleryThreadDockExpanded = true;
        source.InspectorMediaHeightPercent = 45;
        source.InspectorMediaStrip = 6;
        source.InspectorQuoteLines = 9;
        source.InspectorReplyRefs = 20;
        source.InspectorTileMinimumEdge = 156;
        source.InspectorTileMaximumEdge = 244;
        JsonObject expected = Serialize(source); // All profiles already present, so this read is non-materializing.
        foreach (string key in ExcludedKeys) expected.Remove(key);
        expected[nameof(Config.FollowSystemAccent)] = source.FollowSystemAccent;
        expected[nameof(Config.ArchiveThreadListRight)] = source.ArchiveThreadListRight;
        expected["ExportedBy"] = "MeowChan 1.1.0";

        Config input = throughUiSnapshot ? SettingsExportUi.CaptureSavedSnapshot(source) : source;
        JsonObject export = SettingsTransfer.Export(input, "1.1.0+build42");

        Assert.Equal(expected.Select(pair => pair.Key).Order(), export.Select(pair => pair.Key).Order());
        Assert.Empty(expected.Where(pair => !JsonNode.DeepEquals(pair.Value, export[pair.Key])).Select(pair => pair.Key));
        Assert.DoesNotContain("sensitive-", export.ToJsonString(), StringComparison.Ordinal);
        Config imported = export.Deserialize(ConfigJsonContext.Default.Config)!;
        Assert.False(imported.GalleryThreadDockExpanded);
        Assert.Equal(source.InspectorTileCount, imported.InspectorTileCount);
        Assert.Equal(source.InspectorTileSize, imported.InspectorTileSize);
        Assert.Equal(source.InspectorTileMinimumEdge, imported.InspectorTileMinimumEdge);
        Assert.Equal(source.InspectorTileMaximumEdge, imported.InspectorTileMaximumEdge);
        Assert.Equal(source.InspectorPostLimit, imported.InspectorPostLimit);
        Assert.Equal(source.InspectorMediaHeightPercent, imported.InspectorMediaHeightPercent);
        Assert.Equal(source.InspectorMediaStrip, imported.InspectorMediaStrip);
        Assert.Equal(source.InspectorQuoteLines, imported.InspectorQuoteLines);
        Assert.Equal(source.InspectorReplyRefs, imported.InspectorReplyRefs);
        Assert.False(export[nameof(Config.GalleryOverlayControls)]!.GetValue<bool>());
        Assert.True(export[nameof(Config.GalleryAutoHideControls)]!.GetValue<bool>());
    }

    private static JsonObject Serialize(Config config) =>
        JsonSerializer.SerializeToNode(config, ConfigJsonContext.Default.Config)!.AsObject();

    private static Config CreateSourceWithLayouts(int profileCount)
    {
        Config source = new()
        {
            WorkspaceMode = "Advanced",
            GalleryContextOpen = true,
            SettingsBaselineReadingFontSize = "Large",
        };
        foreach (string mode in new[] { "Simple", "Advanced", "Future" }.Take(profileCount))
            source.LayoutProfiles.Add(mode, new PresentationProfile
            {
                CompactDensity = true,
                ArchiveMediaTiles = false,
                ReadingFontSize = "Large",
                ArchiveThreadLayout = "Table",
                ArchiveSplitWidth = 350,
                ColumnWidths = new() { ["Title"] = 271 },
                ColumnVisibility = new() { ["Title"] = true },
                ColumnOrder = new() { ["Title"] = 2 },
            });
        return source;
    }
}
