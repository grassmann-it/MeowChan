using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Storage;
using MeowChan.Desktop.Theming;
using MeowChan.PluginHost.Contracts;

namespace MeowChan;

/// <summary>SP5 and scrub-cache settings use the existing raw-text validation and draft commit path.</summary>
public partial class SettingsEditor
{
    private sealed record LimitRow(SettingsNumberInput Input, TextBlock Label, TextBlock Hint, TextBlock Range, TextBlock Tooltip, TextBlock Error,
        string Key, string HintKey, int Default, int Minimum, int Maximum, Func<Config, int> Read, Action<Config, int> Write, string UnitKey, SettingsResetScope GroupScope);
    private readonly List<LimitRow> _catalogLimitRows = [];
    private sealed record ToggleRow(ToggleSwitch Input, TextBlock Label, TextBlock Hint, TextBlock Tooltip, string Key, bool Default,
        Func<Config, bool> Read, Action<Config, bool> Write, SettingsResetScope GroupScope);
    private readonly List<ToggleRow> _catalogToggleRows = [];

    public string CatalogsGroupLabel => Texts.T("budgets.group.catalogs");
    public string ArchiveIndexGroupLabel => Texts.T("budgets.group.archiveIndex");
    public string BackgroundPolicyGroupLabel => Texts.T("budgets.group.backgroundPolicy");
    public string BackgroundPolicyGroupIntro => Texts.T("budgets.group.backgroundPolicyIntro");
    public string MascotGroupLabel => Texts.T("budgets.group.mascot");
    public string ProductionWorkersHint => NumberHint("budgets.workersHint", ProductionWorkersInput, ResetDefaults.Values.PluginMaximumProductionWorkers);
    public string WorkerIdleMinutesHint => NumberHint("budgets.idleHint", WorkerIdleMinutesInput, ResetDefaults.Values.PluginWorkerIdleMinutes);
    public string SourceHeapMiBHint => NumberHint("budgets.sourceHeapHint", SourceHeapMiBInput, ResetDefaults.Values.PluginSourceHeapMiB);
    public string FilterHeapMiBHint => NumberHint("budgets.filterHeapHint", FilterHeapMiBInput, ResetDefaults.Values.PluginFilterHeapMiB);

    public string BooruDetailLimitsLabel => Texts.T("settings.booruDetails.limits");

    public string WideSidebarLayoutLabel => Texts.T("media.layout.name");
    private bool _wideSidebarReset;

    private void InitializeCatalogLimitRows()
    {
        AddCatalogLimitRow(nameof(Config.ReaderAutomaticReplyLimit), "settings.reader.replies.limit",
            Config.ReaderAutomaticReplyLimitDefault, Config.ReaderAutomaticReplyLimitMinimum, Config.ReaderAutomaticReplyLimitMaximum,
            config => config.ReaderAutomaticReplyLimit, (config, value) => config.ReaderAutomaticReplyLimit = value,
            "settings.unitCount", host: ReaderAutomaticReplyLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.MediaPanelAutoWidthPercent), MediaPageLayout.AutoWidthKey,
            Config.MediaPanelAutoWidthPercentDefault, Config.MediaPanelAutoWidthPercentMinimum, Config.MediaPanelAutoWidthPercentMaximum,
            config => config.MediaPanelAutoWidthPercent, (config, value) => config.MediaPanelAutoWidthPercent = value,
            "settings.unitPercent", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.MediaDockAutoHeightPercent), "media.layout.autoHeight",
            Config.MediaDockAutoHeightPercentDefault, Config.MediaDockAutoHeightPercentMinimum, Config.MediaDockAutoHeightPercentMaximum,
            config => config.MediaDockAutoHeightPercent, (config, value) => config.MediaDockAutoHeightPercent = value,
            "settings.unitPercent", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.MediaDockColumnsFrom), "media.layout.columnsFrom",
            Config.MediaDockColumnsFromDefault, Config.MediaDockColumnsFromMinimum, Config.MediaDockColumnsFromMaximum,
            config => config.MediaDockColumnsFrom, (config, value) => config.MediaDockColumnsFrom = value,
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.MediaDockKeepActionsBelow), "media.layout.keepActionsBelow",
            Config.MediaDockKeepActionsBelowDefault, Config.MediaDockKeepActionsBelowMinimum, Config.MediaDockKeepActionsBelowMaximum,
            config => config.MediaDockKeepActionsBelow, (config, value) => config.MediaDockKeepActionsBelow = value,
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.InspectorMediaInfoWidth), "settings.media.infoColumnWidth",
            Config.InspectorMediaInfoWidthDefault, Config.InspectorMediaInfoWidthMinimum, Config.InspectorMediaInfoWidthMaximum,
            config => config.InspectorMediaInfoWidth, (config, value) => config.InspectorMediaInfoWidth = value,
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.InspectorCompactThumbnailBelow), "settings.downloads.compactPostThumbnailsBelow",
            Config.InspectorCompactThumbnailBelowDefault, Config.InspectorCompactThumbnailBelowMinimum, Config.InspectorCompactThumbnailBelowMaximum,
            config => config.InspectorCompactThumbnailBelow, (config, value) => config.InspectorCompactThumbnailBelow = value,
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.HeaderWidth), "settings.downloads.info.headerWidth",
            DownloadsInfoLayoutSettings.HeaderWidthDefault, DownloadsInfoLayoutSettings.HeaderWidthMinimum, DownloadsInfoLayoutSettings.HeaderWidthMaximum,
            config => config.DownloadsInfoLayout.HeaderWidth,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { HeaderWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.HeaderLabelsWidth), "settings.downloads.info.headerLabelsWidth",
            DownloadsInfoLayoutSettings.HeaderLabelsWidthDefault, DownloadsInfoLayoutSettings.HeaderLabelsWidthMinimum, DownloadsInfoLayoutSettings.HeaderLabelsWidthMaximum,
            config => config.DownloadsInfoLayout.HeaderLabelsWidth,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { HeaderLabelsWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.TwoColumnsWidth), "settings.downloads.info.twoColumnsWidth",
            DownloadsInfoLayoutSettings.TwoColumnsWidthDefault, DownloadsInfoLayoutSettings.TwoColumnsWidthMinimum, DownloadsInfoLayoutSettings.TwoColumnsWidthMaximum,
            config => config.DownloadsInfoLayout.TwoColumnsWidth,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { TwoColumnsWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.ThreeColumnsWidth), "settings.downloads.info.threeColumnsWidth",
            DownloadsInfoLayoutSettings.ThreeColumnsWidthDefault, DownloadsInfoLayoutSettings.ThreeColumnsWidthMinimum, DownloadsInfoLayoutSettings.ThreeColumnsWidthMaximum,
            config => config.DownloadsInfoLayout.ThreeColumnsWidth,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { ThreeColumnsWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.WatchHeight), "settings.downloads.info.watchHeight",
            DownloadsInfoLayoutSettings.WatchHeightDefault, DownloadsInfoLayoutSettings.WatchHeightMinimum, DownloadsInfoLayoutSettings.WatchHeightMaximum,
            config => config.DownloadsInfoLayout.WatchHeight,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { WatchHeight = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.SourceHeight), "settings.downloads.info.sourceHeight",
            DownloadsInfoLayoutSettings.SourceHeightDefault, DownloadsInfoLayoutSettings.SourceHeightMinimum, DownloadsInfoLayoutSettings.SourceHeightMaximum,
            config => config.DownloadsInfoLayout.SourceHeight,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { SourceHeight = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.ReplyLimit), "settings.downloads.info.replyLimit",
            DownloadsInfoLayoutSettings.ReplyLimitDefault, DownloadsInfoLayoutSettings.ReplyLimitMinimum, DownloadsInfoLayoutSettings.ReplyLimitMaximum,
            config => config.DownloadsInfoLayout.ReplyLimit,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { ReplyLimit = value },
            "settings.unitCount", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(DownloadsInfoLayoutSettings.NoticeReadingHeight), "settings.downloads.info.noticeReadingHeight",
            DownloadsInfoLayoutSettings.NoticeReadingHeightDefault, DownloadsInfoLayoutSettings.NoticeReadingHeightMinimum, DownloadsInfoLayoutSettings.NoticeReadingHeightMaximum,
            config => config.DownloadsInfoLayout.NoticeReadingHeight,
            (config, value) => config.DownloadsInfoLayout = config.DownloadsInfoLayout with { NoticeReadingHeight = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogToggleRow("DownloadsPostsSideRepliesEnabled", "settings.downloads.posts.sideRepliesEnabled",
            DownloadsPostsLayoutSettings.SideRepliesEnabledDefault,
            config => config.DownloadsPostsLayout.SideRepliesEnabled,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { SideRepliesEnabled = value },
            host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia);
        AddCatalogLimitRow("DownloadsPostsShortPostMaxChars", "settings.downloads.posts.shortPostMaxChars",
            DownloadsPostsLayoutSettings.ShortPostMaxCharsDefault, DownloadsPostsLayoutSettings.ShortPostMaxCharsMinimum, DownloadsPostsLayoutSettings.ShortPostMaxCharsMaximum,
            config => config.DownloadsPostsLayout.ShortPostMaxChars,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { ShortPostMaxChars = value },
            "settings.unitCount", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsShortPostMaxLines", "settings.downloads.posts.shortPostMaxLines",
            DownloadsPostsLayoutSettings.ShortPostMaxLinesDefault, DownloadsPostsLayoutSettings.ShortPostMaxLinesMinimum, DownloadsPostsLayoutSettings.ShortPostMaxLinesMaximum,
            config => config.DownloadsPostsLayout.ShortPostMaxLines,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { ShortPostMaxLines = value },
            "settings.unitCount", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsSidePostTextMinWidth", "settings.downloads.posts.sidePostTextMinWidth",
            DownloadsPostsLayoutSettings.SidePostTextMinWidthDefault, DownloadsPostsLayoutSettings.SidePostTextMinWidthMinimum, DownloadsPostsLayoutSettings.SidePostTextMinWidthMaximum,
            config => config.DownloadsPostsLayout.SidePostTextMinWidth,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { SidePostTextMinWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsSideReplyMinWidth", "settings.downloads.posts.sideReplyMinWidth",
            DownloadsPostsLayoutSettings.SideReplyMinWidthDefault, DownloadsPostsLayoutSettings.SideReplyMinWidthMinimum, DownloadsPostsLayoutSettings.SideReplyMinWidthMaximum,
            config => config.DownloadsPostsLayout.SideReplyMinWidth,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { SideReplyMinWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsSideReplyMaxWidth", "settings.downloads.posts.sideReplyMaxWidth",
            DownloadsPostsLayoutSettings.SideReplyMaxWidthDefault, DownloadsPostsLayoutSettings.SideReplyMaxWidthMinimum, DownloadsPostsLayoutSettings.SideReplyMaxWidthMaximum,
            config => config.DownloadsPostsLayout.SideReplyMaxWidth,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { SideReplyMaxWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsReplyPreviewMaxLines", "settings.downloads.posts.replyPreviewMaxLines",
            DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesDefault, DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMinimum, DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMaximum,
            config => config.DownloadsPostsLayout.ReplyPreviewMaxLines,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { ReplyPreviewMaxLines = value },
            "settings.unitCount", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsInitialVisibleReplies", "settings.downloads.posts.initialVisibleReplies",
            DownloadsPostsLayoutSettings.InitialVisibleRepliesDefault, DownloadsPostsLayoutSettings.InitialVisibleRepliesMinimum, DownloadsPostsLayoutSettings.InitialVisibleRepliesMaximum,
            config => config.DownloadsPostsLayout.InitialVisibleReplies,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { InitialVisibleReplies = value },
            "settings.unitCount", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsFilterActionLabelsWidth", "settings.downloads.posts.filterActionLabelsWidth",
            DownloadsPostsLayoutSettings.FilterActionLabelsWidthDefault, DownloadsPostsLayoutSettings.FilterActionLabelsWidthMinimum, DownloadsPostsLayoutSettings.FilterActionLabelsWidthMaximum,
            config => config.DownloadsPostsLayout.FilterActionLabelsWidth,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { FilterActionLabelsWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow("DownloadsPostsFilterSearchMinWidth", "settings.downloads.posts.filterSearchMinWidth",
            DownloadsPostsLayoutSettings.FilterSearchMinWidthDefault, DownloadsPostsLayoutSettings.FilterSearchMinWidthMinimum, DownloadsPostsLayoutSettings.FilterSearchMinWidthMaximum,
            config => config.DownloadsPostsLayout.FilterSearchMinWidth,
            (config, value) => config.DownloadsPostsLayout = config.DownloadsPostsLayout with { FilterSearchMinWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(MediaTagDockPreferences.FlyoutWidth), "settings.media.tagFlyoutWidth",
            MediaTagDockPreferences.FlyoutWidthDefault, MediaTagDockPreferences.FlyoutWidthMinimum, MediaTagDockPreferences.FlyoutWidthMaximum,
            config => config.TagDock.FlyoutWidth, (config, value) => config.TagDock = config.TagDock with { FlyoutWidth = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(MediaTagDockPreferences.InlineHeight), "settings.media.tagInlineHeight",
            MediaTagDockPreferences.InlineHeightDefault, MediaTagDockPreferences.InlineHeightMinimum, MediaTagDockPreferences.InlineHeightMaximum,
            config => config.TagDock.InlineHeight, (config, value) => config.TagDock = config.TagDock with { InlineHeight = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.ReaderDayCalendarWidth), "settings.reader.dayCalendarWidth",
            Config.ReaderDayCalendarWidthDefault, Config.ReaderDayCalendarWidthMinimum, Config.ReaderDayCalendarWidthMaximum,
            config => config.ReaderDayCalendarWidth, (config, value) => config.ReaderDayCalendarWidth = value,
            "settings.unitDip", host: ReaderAutomaticReplyLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(MediaTagDockPreferences.MinimumStage), "settings.media.minimumStage",
            MediaTagDockPreferences.MinimumStageDefault, MediaTagDockPreferences.MinimumStageMinimum, MediaTagDockPreferences.MinimumStageMaximum,
            config => config.TagDock.MinimumStage, (config, value) => config.TagDock = config.TagDock with { MinimumStage = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(MediaTagDockPreferences.MaximumStage), "settings.media.maximumStage",
            MediaTagDockPreferences.MaximumStageDefault, MediaTagDockPreferences.MaximumStageMinimum, MediaTagDockPreferences.MaximumStageMaximum,
            config => config.TagDock.MaximumStage, (config, value) => config.TagDock = config.TagDock with { MaximumStage = value },
            "settings.unitDip", host: MediaDockLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.ArchiveThreadStripCardMinWidth), "settings.archive.stripCardWidth",
            Config.ArchiveThreadStripCardMinWidthDefault, Config.ArchiveThreadStripCardMinWidthMinimum, Config.ArchiveThreadStripCardMinWidthMaximum,
            config => config.ArchiveThreadStripCardMinWidth, (config, value) => config.ArchiveThreadStripCardMinWidth = value,
            "settings.unitDip", host: ReaderAutomaticReplyLimitRows, scope: SettingsResetScope.ReadingMedia, hintKey: "settings.booruDetails.range");
        foreach (Config.BooruDetailLimit limit in Config.BooruDetailLimits)
            AddCatalogLimitRow(limit.Name, limit.Label, limit.Default, limit.Minimum, limit.Maximum, limit.Read, limit.Write,
                limit.Unit, host: BooruDetailLimitRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.GtkCssImportLimitKiB), "settings.userThemes.gtkCssLimit",
            GtkCssColorExtractor.DefaultKiB, GtkCssColorExtractor.MinimumKiB, GtkCssColorExtractor.MaximumKiB,
            config => config.GtkCssImportLimitKiB, (config, value) => config.GtkCssImportLimitKiB = value,
            "settings.unitKiB", host: LimitsThemeImportRows, scope: SettingsResetScope.LimitsImport);
        AddCatalogLimitRow(nameof(Config.LanguagePackEntries), "budgets.languagePackEntries",
            Config.LanguagePackEntriesDefault, Config.LanguagePackEntriesMinimum, Config.LanguagePackEntriesMaximum,
            config => config.LanguagePackEntries, (config, value) => config.LanguagePackEntries = value,
            host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.ThemeManifestKiB), "budgets.themeManifest",
            DesignTokenBounds.ThemeFileLimitKiBDefault, DesignTokenBounds.ThemeFileLimitKiBMinimum, DesignTokenBounds.ThemeFileLimitKiBMaximum,
            config => config.ThemeManifestKiB, (config, value) => config.ThemeManifestKiB = value,
            "settings.unitKiB", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.ThemeTokenEntries), "budgets.themeTokenEntries",
            DesignTokenBounds.ThemeTokenMaxEntriesDefault, DesignTokenBounds.ThemeTokenMaxEntriesMinimum, DesignTokenBounds.ThemeTokenMaxEntriesMaximum,
            config => config.ThemeTokenEntries, (config, value) => config.ThemeTokenEntries = value,
            "settings.unitCount", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.ThemePackMiB), "budgets.themePack",
            ThemePackageLimits.PackDefault, ThemePackageLimits.PackMinimum, ThemePackageLimits.PackMaximum,
            config => config.ThemePackMiB, (config, value) => config.ThemePackMiB = value,
            "settings.unitMiB", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.ThemeFontsMiB), "budgets.themeFonts",
            ThemePackageLimits.FontsDefault, ThemePackageLimits.FontsMinimum, ThemePackageLimits.FontsMaximum,
            config => config.ThemeFontsMiB, (config, value) => config.ThemeFontsMiB = value,
            "settings.unitMiB", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.ThemeFontFileKiB), "budgets.themeFontFile",
            ThemePackageLimits.FontFileDefault, ThemePackageLimits.FontFileMinimum, ThemePackageLimits.FontFileMaximum,
            config => config.ThemeFontFileKiB, (config, value) => config.ThemeFontFileKiB = value,
            "settings.unitKiB", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.ThemeFontFiles), "budgets.themeFontFiles",
            ThemePackageLimits.FontFilesDefault, ThemePackageLimits.FontFilesMinimum, ThemePackageLimits.FontFilesMaximum,
            config => config.ThemeFontFiles, (config, value) => config.ThemeFontFiles = value,
            "settings.unitCount", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.IconMaskMaxDimensionPx), "budgets.iconMask",
            ThemePackageLimits.IconMaskDefault, ThemePackageLimits.IconMaskMinimum, ThemePackageLimits.IconMaskMaximum,
            config => config.IconMaskMaxDimensionPx, (config, value) => config.IconMaskMaxDimensionPx = value,
            "budgets.iconPixels", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.IconCacheBudgetMiB), "budgets.iconCache",
            ThemePackageLimits.IconCacheDefault, ThemePackageLimits.IconCacheMinimum, ThemePackageLimits.IconCacheMaximum,
            config => config.IconCacheBudgetMiB, (config, value) => config.IconCacheBudgetMiB = value,
            "settings.unitMiB", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.SystemFontFamilyLimit), "budgets.systemFontFamilies",
            SystemFontCatalog.FamilyLimitDefault, SystemFontCatalog.FamilyLimitMinimum, SystemFontCatalog.FamilyLimitMaximum,
            config => config.SystemFontFamilyLimit, (config, value) => config.SystemFontFamilyLimit = value,
            "settings.unitCount", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.SystemFontConfigKiB), "budgets.systemFontConfig",
            SystemFontCatalog.ConfigKiBDefault, SystemFontCatalog.ConfigKiBMinimum, SystemFontCatalog.ConfigKiBMaximum,
            config => config.SystemFontConfigKiB, (config, value) => config.SystemFontConfigKiB = value,
            "settings.unitKiB", host: LimitsCatalogsDynamicRows, scope: SettingsResetScope.LimitsCatalogs, hintKey: "budgets.themeRange");
        AddCatalogLimitRow(nameof(Config.DownloadAttemptsPerFile), "settings.downloadAttemptsPerFile",
            Config.DownloadAttemptsPerFileDefault, Config.DownloadAttemptsPerFileMinimum, Config.DownloadAttemptsPerFileMaximum,
            config => config.DownloadAttemptsPerFile, (config, value) => config.DownloadAttemptsPerFile = value,
            host: SettingsDownloadsPerformanceBody, scope: SettingsResetScope.DownloadsPerformance);
        AddCatalogLimitRow(nameof(Config.DownloadNotFoundRetries), "settings.downloadNotFoundRetries",
            DownloadRetryPolicy.NotFoundRetriesDefault, DownloadRetryPolicy.NotFoundRetriesMinimum, DownloadRetryPolicy.NotFoundRetriesMaximum,
            config => config.DownloadNotFoundRetries, (config, value) => config.DownloadNotFoundRetries = value,
            host: SettingsDownloadsPerformanceBody, scope: SettingsResetScope.DownloadsPerformance);
        AddCatalogLimitRow(nameof(Config.DownloadFirstRetryMinutes), "settings.downloadFirstRetryMinutes",
            Config.DownloadFirstRetryMinutesDefault, Config.DownloadRetryMinutesMinimum, Config.DownloadRetryMinutesMaximum,
            config => config.DownloadFirstRetryMinutes, (config, value) => config.DownloadFirstRetryMinutes = value,
            "settings.unitMinutes", host: SettingsDownloadsPerformanceBody, scope: SettingsResetScope.DownloadsPerformance);
        AddCatalogLimitRow(nameof(Config.DownloadLaterRetryMinutes), "settings.downloadLaterRetryMinutes",
            Config.DownloadLaterRetryMinutesDefault, Config.DownloadRetryMinutesMinimum, Config.DownloadRetryMinutesMaximum,
            config => config.DownloadLaterRetryMinutes, (config, value) => config.DownloadLaterRetryMinutes = value,
            "settings.unitMinutes", host: SettingsDownloadsPerformanceBody, scope: SettingsResetScope.DownloadsPerformance);
        AddCatalogLimitRow(nameof(Config.BackgroundOriginalMiB), "budgets.backgroundOriginalMiB",
            Config.BackgroundOriginalMiBDefault, Config.BackgroundOriginalMiBMinimum, Config.BackgroundOriginalMiBMaximum,
            config => config.BackgroundOriginalMiB, (config, value) => config.BackgroundOriginalMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.BackgroundDecodeMiB), "budgets.backgroundDecodeMiB",
            Config.BackgroundDecodeMiBDefault, Config.BackgroundDecodeMiBMinimum, Config.BackgroundDecodeMiBMaximum,
            config => config.BackgroundDecodeMiB, (config, value) => config.BackgroundDecodeMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.ThumbnailCacheMiB), "budgets.thumbnailCacheMiB",
            Config.ThumbnailCacheMiBDefault, Config.ThumbnailCacheMiBMinimum, Config.ThumbnailCacheMiBMaximum,
            config => config.ThumbnailCacheMiB, (config, value) => config.ThumbnailCacheMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.InspectorPosterCacheMiB), "budgets.inspectorPosterCacheMiB",
            Config.InspectorPosterCacheMiBDefault, Config.InspectorPosterCacheMiBMinimum, Config.InspectorPosterCacheMiBMaximum,
            config => config.InspectorPosterCacheMiB, (config, value) => config.InspectorPosterCacheMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.ActivePreviewMiB), "budgets.activePreviewMiB",
            Config.ActivePreviewMiBDefault, Config.ActivePreviewMiBMinimum, Config.ActivePreviewMiBMaximum,
            config => config.ActivePreviewMiB, (config, value) => config.ActivePreviewMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.PosterPreviewInputMiB), "budgets.posterPreviewInputMiB",
            Config.PosterPreviewInputMiBDefault, Config.PosterPreviewInputMiBMinimum, Config.PosterPreviewInputMiBMaximum,
            config => config.PosterPreviewInputMiB, (config, value) => config.PosterPreviewInputMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.ReaderProjectionMiB), "budgets.readerProjectionMiB",
            Config.ReaderProjectionMiBDefault, Config.ReaderProjectionMiBMinimum, Config.ReaderProjectionMiBMaximum,
            config => config.ReaderProjectionMiB, (config, value) => config.ReaderProjectionMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.PerfHistoryMiB), "budgets.perfHistoryMiB",
            Config.PerfHistoryMiBDefault, Config.PerfHistoryMiBMinimum, Config.PerfHistoryMiBMaximum,
            config => config.PerfHistoryMiB, (config, value) => config.PerfHistoryMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.ToastPopupMiB), "budgets.toastPopupMiB",
            Config.ToastPopupMiBDefault, Config.ToastPopupMiBMinimum, Config.ToastPopupMiBMaximum,
            config => config.ToastPopupMiB, (config, value) => config.ToastPopupMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews);
        AddCatalogLimitRow(nameof(Config.GalleryImageFileMiB), "budgets.galleryImageFileMiB",
            Config.GalleryImageFileMiBDefault, Config.GalleryImageFileMiBMinimum, Config.GalleryImageFileMiBMaximum,
            config => config.GalleryImageFileMiB, (config, value) => config.GalleryImageFileMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "budgets.mediaDecoderLimitHint");
        AddCatalogLimitRow(nameof(Config.GalleryImageMegapixels), "budgets.galleryImageMegapixels",
            Config.GalleryImageMegapixelsDefault, Config.GalleryImageMegapixelsMinimum, Config.GalleryImageMegapixelsMaximum,
            config => config.GalleryImageMegapixels, (config, value) => config.GalleryImageMegapixels = value,
            "settings.unitMegapixels", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "budgets.mediaDecoderLimitHint");
        AddCatalogLimitRow(nameof(Config.GalleryAnimationFileMiB), "budgets.galleryAnimationFileMiB",
            Config.GalleryAnimationFileMiBDefault, Config.GalleryAnimationFileMiBMinimum, Config.GalleryAnimationFileMiBMaximum,
            config => config.GalleryAnimationFileMiB, (config, value) => config.GalleryAnimationFileMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "budgets.mediaDecoderLimitHint");
        AddCatalogLimitRow(nameof(Config.GalleryAnimationMegapixels), "budgets.galleryAnimationMegapixels",
            Config.GalleryAnimationMegapixelsDefault, Config.GalleryAnimationMegapixelsMinimum, Config.GalleryAnimationMegapixelsMaximum,
            config => config.GalleryAnimationMegapixels, (config, value) => config.GalleryAnimationMegapixels = value,
            "settings.unitMegapixels", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "budgets.mediaDecoderLimitHint");
        AddCatalogLimitRow(nameof(Config.GalleryAnimationFrames), "budgets.galleryAnimationFrames",
            Config.GalleryAnimationFramesDefault, Config.GalleryAnimationFramesMinimum, Config.GalleryAnimationFramesMaximum,
            config => config.GalleryAnimationFrames, (config, value) => config.GalleryAnimationFrames = value,
            host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "budgets.mediaDecoderLimitHint");
        AddCatalogLimitRow(nameof(Config.VideoPreviewFileMiB), "budgets.videoPreviewFileMiB",
            Config.VideoPreviewFileMiBDefault, Config.VideoPreviewFileMiBMinimum, Config.VideoPreviewFileMiBMaximum,
            config => config.VideoPreviewFileMiB, (config, value) => config.VideoPreviewFileMiB = value,
            "settings.unitMiB", host: LimitsMediaDecoderRows, scope: SettingsResetScope.LimitsPreviews, hintKey: "budgets.mediaDecoderLimitHint");
        AddCatalogLimitRow(nameof(Config.BoardArchiveCacheLimit), "budgets.boardArchiveCacheLimit",
            Config.BoardArchiveCacheLimitDefault, Config.BoardArchiveCacheLimitMinimum, Config.BoardArchiveCacheLimitMaximum,
            config => config.BoardArchiveCacheLimit, (config, value) => config.BoardArchiveCacheLimit = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.BooruHiddenTagTooltipLimit), "budgets.booruHiddenTagTooltipLimit",
            Config.BooruHiddenTagTooltipLimitDefault, Config.BooruHiddenTagTooltipLimitMinimum, Config.BooruHiddenTagTooltipLimitMaximum,
            config => config.BooruHiddenTagTooltipLimit, (config, value) => config.BooruHiddenTagTooltipLimit = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.BooruSearchHistoryLimit), "budgets.booruSearchHistoryLimit",
            Config.BooruSearchHistoryLimitDefault, Config.BooruSearchHistoryLimitMinimum, Config.BooruSearchHistoryLimitMaximum,
            config => config.BooruSearchHistoryLimit, (config, value) => config.BooruSearchHistoryLimit = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.BooruPinnedTagLimit), "budgets.booruPinnedTagLimit",
            Config.BooruPinnedTagLimitDefault, Config.BooruPinnedTagLimitMinimum, Config.BooruPinnedTagLimitMaximum,
            config => config.BooruPinnedTagLimit, (config, value) => config.BooruPinnedTagLimit = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.BooruSearchMemoryScopeLimit), "budgets.booruSearchMemoryScopeLimit",
            Config.BooruSearchMemoryScopeLimitDefault, Config.BooruSearchMemoryScopeLimitMinimum, Config.BooruSearchMemoryScopeLimitMaximum,
            config => config.BooruSearchMemoryScopeLimit, (config, value) => config.BooruSearchMemoryScopeLimit = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.MediaTrashDays), "mediaTrash.days",
            MediaTrashPolicy.DefaultDays, MediaTrashPolicy.MinDays, MediaTrashPolicy.MaxDays,
            config => config.MediaTrashDays, (config, value) => config.MediaTrashDays = value,
            "stats.settings.unitDays", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.MediaTrashGiB), "mediaTrash.gib",
            MediaTrashPolicy.DefaultGiB, MediaTrashPolicy.MinGiB, MediaTrashPolicy.MaxGiB,
            config => config.MediaTrashGiB, (config, value) => config.MediaTrashGiB = value,
            "settings.unitGiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.MediaTrashWarning), "mediaTrash.threshold",
            MediaTrashPolicy.DefaultWarning, MediaTrashPolicy.MinWarning, MediaTrashPolicy.MaxWarning,
            config => config.MediaTrashWarning, (config, value) => config.MediaTrashWarning = value,
            "settings.unitPercent", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        // Rows per page of filename search, hash search and media alternatives.
        AddCatalogLimitRow(nameof(Config.FilenameSearchPageSize), "budgets.filenameSearchPageSize",
            Config.FilenameSearchPageSizeDefault, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum,
            config => config.FilenameSearchPageSize, (config, value) => config.FilenameSearchPageSize = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.MediaHashSearchPageSize), "budgets.mediaHashSearchPageSize",
            Config.MediaHashSearchPageSizeDefault, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum,
            config => config.MediaHashSearchPageSize, (config, value) => config.MediaHashSearchPageSize = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.MediaConflictsPageSize), "budgets.mediaConflictsPageSize",
            Config.MediaConflictsPageSizeDefault, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum,
            config => config.MediaConflictsPageSize, (config, value) => config.MediaConflictsPageSize = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        // Local photo similarity index (pHash, Zuschnitt B): defaults and bounds follow phash-api-2026-12-06.
        AddCatalogToggleRow(nameof(Config.PhotoHashEnabled), "budgets.photoHashEnabled", defaultValue: false,
            config => config.PhotoHashEnabled, (config, value) => config.PhotoHashEnabled = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogToggleRow(nameof(Config.PhotoHashVideoPostersEnabled), "budgets.photoHashVideoPostersEnabled", defaultValue: false,
            config => config.PhotoHashVideoPostersEnabled, (config, value) => config.PhotoHashVideoPostersEnabled = value,
            host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashDistance), "budgets.photoHashDistance", 8, 0, 64,
            config => config.PhotoHashDistance, (config, value) => config.PhotoHashDistance = value,
            "settings.unitBits", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashMaxResults), "budgets.photoHashMaxResults", 100, 1, 500,
            config => config.PhotoHashMaxResults, (config, value) => config.PhotoHashMaxResults = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashCpuPercent), "budgets.photoHashCpuPercent", 50, 5, 100,
            config => config.PhotoHashCpuPercent, (config, value) => config.PhotoHashCpuPercent = value,
            "settings.unitPercent", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashParallelism), "budgets.photoHashParallelism", 1, 1, 2,
            config => config.PhotoHashParallelism, (config, value) => config.PhotoHashParallelism = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashFileMiB), "budgets.photoHashFileMiB", 32, 1, 64,
            config => config.PhotoHashFileMiB, (config, value) => config.PhotoHashFileMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashMegapixels), "budgets.photoHashMegapixels", 24, 1, 40,
            config => config.PhotoHashMegapixels, (config, value) => config.PhotoHashMegapixels = value,
            "settings.unitMegapixels", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashDecodeMiB), "budgets.photoHashDecodeMiB", 32, 8, 128,
            config => config.PhotoHashDecodeMiB, (config, value) => config.PhotoHashDecodeMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashCacheMiB), "budgets.photoHashCacheMiB", 64, 8, 512,
            config => config.PhotoHashCacheMiB, (config, value) => config.PhotoHashCacheMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PageHeaderTitleMinWidth), "interface.pageHeaderTitleMinWidth",
            Config.PageHeaderTitleMinWidthDefault, Config.PageHeaderTitleMinWidthMinimum, Config.PageHeaderTitleMinWidthMaximum,
            config => config.PageHeaderTitleMinWidth, (config, value) => config.PageHeaderTitleMinWidth = value,
            "settings.unitDip", host: InterfacePageHeaderRows, scope: SettingsResetScope.Interface);
        AddCatalogToggleRow(nameof(Config.WideSidebarAutoOpen), "media.layout.wideAutoOpen", true,
            config => config.WideSidebarAutoOpen, (config, value) => config.WideSidebarAutoOpen = value,
            host: InterfaceWideSidebarRows, scope: SettingsResetScope.Interface);
        AddCatalogLimitRow(nameof(Config.WideSidebarThreshold), "media.layout.wideThreshold",
            Config.WideSidebarThresholdDefault, Config.WideSidebarThresholdMinimum, Config.WideSidebarThresholdMaximum,
            config => config.WideSidebarThreshold, (config, value) => config.WideSidebarThreshold = value,
            "settings.unitDip", host: InterfaceWideSidebarRows, scope: SettingsResetScope.Interface, hintKey: "settings.booruDetails.range");
        AddCatalogLimitRow(nameof(Config.PhotoHashStartupSeconds), "budgets.photoHashStartupSeconds",
            Config.PhotoHashStartupDefault, Config.PhotoHashStartupMin, Config.PhotoHashStartupMax,
            config => config.PhotoHashStartupSeconds, (config, value) => config.PhotoHashStartupSeconds = value,
            "settings.unitSeconds", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashBatchSize), "budgets.photoHashBatchSize",
            Config.PhotoHashBatchDefault, Config.PhotoHashBatchMin, Config.PhotoHashBatchMax,
            config => config.PhotoHashBatchSize, (config, value) => config.PhotoHashBatchSize = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashFailureEntries), "budgets.photoHashFailureEntries",
            Config.PhotoHashFailuresDefault, Config.PhotoHashFailuresMin, Config.PhotoHashFailuresMax,
            config => config.PhotoHashFailureEntries, (config, value) => config.PhotoHashFailureEntries = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.ContactSheetMaxTiles), "budgets.contactSheetMaxTiles",
            Config.ContactSheetMaxTilesDefault, Config.ContactSheetMaxTilesMinimum, Config.ContactSheetMaxTilesMaximum,
            config => config.ContactSheetMaxTiles, (config, value) => config.ContactSheetMaxTiles = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.ArchivePageSize), "budgets.archivePageSize",
            Config.ArchivePageSizeDefault, Config.ArchivePageSizeMinimum, Config.ArchivePageSizeMaximum,
            config => config.ArchivePageSize, (config, value) => config.ArchivePageSize = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.ReaderFindMaxPosts), "budgets.readerFindMaxPosts",
            Config.ReaderFindMaxPostsDefault, Config.ReaderFindMaxPostsMinimum, Config.ReaderFindMaxPostsMaximum,
            config => config.ReaderFindMaxPosts, (config, value) => config.ReaderFindMaxPosts = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.ReaderFindMaxHits), "budgets.readerFindMaxHits",
            Config.ReaderFindMaxHitsDefault, Config.ReaderFindMaxHitsMinimum, Config.ReaderFindMaxHitsMaximum,
            config => config.ReaderFindMaxHits, (config, value) => config.ReaderFindMaxHits = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.ReaderFindMaxTextMiB), "budgets.readerFindMaxTextMiB",
            Config.ReaderFindMaxTextMiBDefault, Config.ReaderFindMaxTextMiBMinimum, Config.ReaderFindMaxTextMiBMaximum,
            config => config.ReaderFindMaxTextMiB, (config, value) => config.ReaderFindMaxTextMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashWarmCacheMiB), "budgets.photoHashWarmCacheMiB",
            Config.PhotoHashWarmCacheMiBDefault, Config.PhotoHashWarmCacheMiBMinimum, Config.PhotoHashWarmCacheMiBMaximum,
            config => config.PhotoHashWarmCacheMiB, (config, value) => config.PhotoHashWarmCacheMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashPosterBufferMiB), "budgets.photoHashPosterBufferMiB",
            Config.PhotoHashPosterBufferMiBDefault, Config.PhotoHashPosterBufferMiBMinimum, Config.PhotoHashPosterBufferMiBMaximum,
            config => config.PhotoHashPosterBufferMiB, (config, value) => config.PhotoHashPosterBufferMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashPosterMemoEntries), "budgets.photoHashPosterMemoEntries",
            Config.PhotoHashPosterMemoEntriesDefault, Config.PhotoHashPosterMemoEntriesMinimum, Config.PhotoHashPosterMemoEntriesMaximum,
            config => config.PhotoHashPosterMemoEntries, (config, value) => config.PhotoHashPosterMemoEntries = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashManifestCacheMiB), "budgets.photoHashManifestCacheMiB",
            Config.PhotoHashManifestCacheMiBDefault, Config.PhotoHashManifestCacheMiBMinimum, Config.PhotoHashManifestCacheMiBMaximum,
            config => config.PhotoHashManifestCacheMiB, (config, value) => config.PhotoHashManifestCacheMiB = value,
            "settings.unitMiB", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashManifestCacheViews), "budgets.photoHashManifestCacheViews",
            Config.PhotoHashManifestCacheViewsDefault, Config.PhotoHashManifestCacheViewsMinimum, Config.PhotoHashManifestCacheViewsMaximum,
            config => config.PhotoHashManifestCacheViews, (config, value) => config.PhotoHashManifestCacheViews = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashMemoEntries), "budgets.photoHashMemoEntries",
            Config.PhotoHashMemoEntriesDefault, Config.PhotoHashMemoEntriesMinimum, Config.PhotoHashMemoEntriesMaximum,
            config => config.PhotoHashMemoEntries, (config, value) => config.PhotoHashMemoEntries = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashPassIntervalSeconds), "budgets.photoHashPassIntervalSeconds",
            Config.PhotoHashPassIntervalSecondsDefault, Config.PhotoHashPassIntervalSecondsMinimum, Config.PhotoHashPassIntervalSecondsMaximum,
            config => config.PhotoHashPassIntervalSeconds, (config, value) => config.PhotoHashPassIntervalSeconds = value,
            "settings.unitSeconds", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashCandidateBatchSize), "budgets.photoHashCandidateBatchSize",
            Config.PhotoHashCandidateBatchSizeDefault, Config.PhotoHashCandidateBatchSizeMinimum, Config.PhotoHashCandidateBatchSizeMaximum,
            config => config.PhotoHashCandidateBatchSize, (config, value) => config.PhotoHashCandidateBatchSize = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PhotoHashPreviewParallelism), "budgets.photoHashPreviewParallelism",
            Config.PhotoHashPreviewParallelismDefault, Config.PhotoHashPreviewParallelismMinimum, Config.PhotoHashPreviewParallelismMaximum,
            config => config.PhotoHashPreviewParallelism, (config, value) => config.PhotoHashPreviewParallelism = value,
            "settings.unitCount", host: LimitsArchiveIndexDynamicRows, scope: SettingsResetScope.LimitsArchiveIndex);
        AddCatalogLimitRow(nameof(Config.PluginSourcesPerWorker), "budgets.pluginSourcesPerWorker",
            Config.PluginSourcesPerWorkerDefault, Config.PluginSourcesPerWorkerMinimum, Config.PluginSourcesPerWorkerMaximum,
            config => config.PluginSourcesPerWorker, (config, value) => config.PluginSourcesPerWorker = value,
            host: SettingsWorkerBudgetsDynamicRows, scope: SettingsResetScope.LimitsWorkerBudgets);
        AddCatalogLimitRow(nameof(Config.PluginSharedCrashIsolationThreshold), "budgets.pluginSharedCrashIsolation",
            PluginWorkerOptions.SharedCrashIsolationThresholdDefault, PluginWorkerOptions.SharedCrashIsolationThresholdMinimum,
            PluginWorkerOptions.SharedCrashIsolationThresholdMaximum,
            config => config.PluginSharedCrashIsolationThreshold, (config, value) => config.PluginSharedCrashIsolationThreshold = value,
            host: SettingsWorkerBudgetsDynamicRows, scope: SettingsResetScope.LimitsWorkerBudgets);
        AddCatalogLimitRow(nameof(Config.PluginConsecutiveFailedStartLimit), "budgets.pluginConsecutiveFailedStarts",
            PluginWorkerOptions.ConsecutiveFailedStartsDefault, PluginWorkerOptions.ConsecutiveFailedStartsMinimum,
            PluginWorkerOptions.ConsecutiveFailedStartsMaximum,
            config => config.PluginConsecutiveFailedStartLimit, (config, value) => config.PluginConsecutiveFailedStartLimit = value,
            host: SettingsWorkerBudgetsDynamicRows, scope: SettingsResetScope.LimitsWorkerBudgets);
        AddCatalogLimitRow(nameof(Config.PluginExitDrainGraceSeconds), "budgets.pluginExitDrainGraceSeconds",
            PluginWorkerOptions.ExitDrainGraceSecondsDefault, PluginWorkerOptions.ExitDrainGraceSecondsMinimum,
            PluginWorkerOptions.ExitDrainGraceSecondsMaximum,
            config => config.PluginExitDrainGraceSeconds, (config, value) => config.PluginExitDrainGraceSeconds = value,
            "settings.unitSeconds", host: SettingsWorkerBudgetsDynamicRows, scope: SettingsResetScope.LimitsWorkerBudgets);
        // P53-PERF-V3 operating limits: grouped under "Advanced: background, tray & pacing", reset/exported with the other limits.
        AddCatalogLimitRow(nameof(Config.BooruWatcherIntervalMinutes), "budgets.booruWatcherInterval",
            Config.BooruWatcherIntervalMinutesDefault, Config.BooruWatcherIntervalMinutesMinimum, Config.BooruWatcherIntervalMinutesMaximum,
            config => config.BooruWatcherIntervalMinutes, (config, value) => config.BooruWatcherIntervalMinutes = value, "settings.unitMinutes");
        AddCatalogToggleRow(nameof(Config.BackgroundProfileEnabled), "settings.backgroundProfile", defaultValue: false,
            config => config.BackgroundProfileEnabled, (config, value) => config.BackgroundProfileEnabled = value);
        AddCatalogLimitRow(nameof(Config.DownloadTrimAfterJobs), "budgets.downloadTrimAfterJobs",
            Config.DownloadTrimAfterJobsDefault, Config.DownloadTrimAfterJobsMinimum, Config.DownloadTrimAfterJobsMaximum,
            config => config.DownloadTrimAfterJobs, (config, value) => config.DownloadTrimAfterJobs = value);
        AddCatalogLimitRow(nameof(Config.DownloadWaveTrimThresholdMiB), "budgets.downloadWaveTrimThresholdMiB",
            Config.DownloadWaveTrimThresholdMiBDefault, Config.DownloadWaveTrimThresholdMiBMinimum, Config.DownloadWaveTrimThresholdMiBMaximum,
            config => config.DownloadWaveTrimThresholdMiB, (config, value) => config.DownloadWaveTrimThresholdMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.DownloadWaveTrimDelaySeconds), "budgets.downloadWaveTrimDelaySeconds",
            Config.DownloadWaveTrimDelaySecondsDefault, Config.DownloadWaveTrimDelaySecondsMinimum, Config.DownloadWaveTrimDelaySecondsMaximum,
            config => config.DownloadWaveTrimDelaySeconds, (config, value) => config.DownloadWaveTrimDelaySeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.SkiaResourceCacheMiB), "budgets.skiaResourceCacheMiB",
            Config.SkiaResourceCacheMiBDefault, Config.SkiaResourceCacheMiBMinimum, Config.SkiaResourceCacheMiBMaximum,
            config => config.SkiaResourceCacheMiB, (config, value) => config.SkiaResourceCacheMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.SkiaFontCacheMiB), "budgets.skiaFontCacheMiB",
            Config.SkiaFontCacheMiBDefault, Config.SkiaFontCacheMiBMinimum, Config.SkiaFontCacheMiBMaximum,
            config => config.SkiaFontCacheMiB, (config, value) => config.SkiaFontCacheMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.ForeignThemeFileKiB), "budgets.foreignThemeFileKiB",
            Config.ForeignThemeFileKiBDefault, Config.ForeignThemeFileKiBMinimum, Config.ForeignThemeFileKiBMaximum,
            config => config.ForeignThemeFileKiB, (config, value) => config.ForeignThemeFileKiB = value, "settings.unitKiB");
        AddCatalogLimitRow(nameof(Config.CompletionScanTrayMilliseconds), "budgets.completionScanTrayMilliseconds",
            Registry.CompletionScanTrayMillisecondsDefault, Registry.CompletionScanTrayMillisecondsMinimum, Registry.CompletionScanTrayMillisecondsMaximum,
            config => config.CompletionScanTrayMilliseconds, (config, value) => config.CompletionScanTrayMilliseconds = value, "settings.unitMilliseconds");
        AddCatalogLimitRow(nameof(Config.CompletionScanVisibleMilliseconds), "budgets.completionScanVisibleMilliseconds",
            Registry.CompletionScanVisibleMillisecondsDefault, Registry.CompletionScanVisibleMillisecondsMinimum, Registry.CompletionScanVisibleMillisecondsMaximum,
            config => config.CompletionScanVisibleMilliseconds, (config, value) => config.CompletionScanVisibleMilliseconds = value, "settings.unitMilliseconds");
        AddCatalogLimitRow(nameof(Config.TrayHostProbeMinutes), "budgets.trayHostProbeMinutes",
            Config.TrayHostProbeMinutesDefault, Config.TrayHostProbeMinutesMinimum, Config.TrayHostProbeMinutesMaximum,
            config => config.TrayHostProbeMinutes, (config, value) => config.TrayHostProbeMinutes = value, "settings.unitMinutes");
        AddCatalogLimitRow(nameof(Config.ProfileActivationTimeoutMilliseconds), "budgets.profileActivationTimeoutMilliseconds",
            Config.ProfileActivationTimeoutMillisecondsDefault, Config.ProfileActivationTimeoutMillisecondsMinimum,
            Config.ProfileActivationTimeoutMillisecondsMaximum,
            config => config.ProfileActivationTimeoutMilliseconds, (config, value) => config.ProfileActivationTimeoutMilliseconds = value,
            "settings.unitMilliseconds");
        AddCatalogLimitRow(nameof(Config.DroppedLinkFileMaxKiB), "budgets.droppedLinkFileMaxKiB",
            Config.DroppedLinkFileMaxKiBDefault, Config.DroppedLinkFileMaxKiBMinimum, Config.DroppedLinkFileMaxKiBMaximum,
            config => config.DroppedLinkFileMaxKiB, (config, value) => config.DroppedLinkFileMaxKiB = value, "settings.unitKiB");
        AddCatalogLimitRow(nameof(Config.DirtyResourceBudget), "budgets.dirtyResourceBudget",
            Config.DirtyResourceBudgetDefault, Config.DirtyResourceBudgetMinimum, Config.DirtyResourceBudgetMaximum,
            config => config.DirtyResourceBudget, (config, value) => config.DirtyResourceBudget = value);
        AddCatalogLimitRow(nameof(Config.CompletedMediaVerificationBacklog), "budgets.verificationBacklog",
            Config.CompletedMediaVerificationBacklogDefault, Config.CompletedMediaVerificationBacklogMinimum,
            Config.CompletedMediaVerificationBacklogMaximum,
            config => config.CompletedMediaVerificationBacklog, (config, value) => config.CompletedMediaVerificationBacklog = value);
        AddCatalogLimitRow(nameof(Config.SessionVerifiedMediaHours), "budgets.sessionVerifiedHours",
            Config.SessionVerifiedMediaHoursDefault, Config.SessionVerifiedMediaHoursMinimum, Config.SessionVerifiedMediaHoursMaximum,
            config => config.SessionVerifiedMediaHours, (config, value) => config.SessionVerifiedMediaHours = value, "settings.unitHours");
        AddCatalogLimitRow(nameof(Config.PluginWorkerGen0BudgetMiB), "budgets.pluginWorkerShortLivedMiB",
            Config.PluginWorkerGen0BudgetMiBDefault, Config.PluginWorkerGen0BudgetMiBMinimum, Config.PluginWorkerGen0BudgetMiBMaximum,
            config => config.PluginWorkerGen0BudgetMiB, (config, value) => config.PluginWorkerGen0BudgetMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.ClipboardPollIntervalSeconds), "budgets.clipboardPollIntervalSeconds",
            Config.ClipboardPollIntervalSecondsDefault, Config.ClipboardPollIntervalSecondsMinimum, Config.ClipboardPollIntervalSecondsMaximum,
            config => config.ClipboardPollIntervalSeconds, (config, value) => config.ClipboardPollIntervalSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.AdmissionDuplicateLinkLimit), "budgets.admissionDuplicateLinkLimit",
            Config.AdmissionDuplicateLinkLimitDefault, Config.AdmissionDuplicateLinkLimitMinimum, Config.AdmissionDuplicateLinkLimitMaximum,
            config => config.AdmissionDuplicateLinkLimit, (config, value) => config.AdmissionDuplicateLinkLimit = value);
        AddCatalogLimitRow(nameof(Config.AdmissionRevealMilliseconds), "budgets.admissionRevealMilliseconds",
            Config.AdmissionRevealMillisecondsDefault, Config.AdmissionRevealMillisecondsMinimum, Config.AdmissionRevealMillisecondsMaximum,
            config => config.AdmissionRevealMilliseconds, (config, value) => config.AdmissionRevealMilliseconds = value, "settings.unitMilliseconds");
        AddCatalogLimitRow(nameof(Config.RestoreStartWindowSeconds), "budgets.restoreStartWindowSeconds",
            Config.RestoreStartWindowSecondsDefault, Config.RestoreStartWindowSecondsMinimum, Config.RestoreStartWindowSecondsMaximum,
            config => config.RestoreStartWindowSeconds, (config, value) => config.RestoreStartWindowSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.CompletedMediaVerificationStartDelaySeconds), "budgets.verificationStartDelay",
            Config.CompletedMediaVerificationStartDelaySecondsDefault, Config.CompletedMediaVerificationStartDelaySecondsMinimum, Config.CompletedMediaVerificationStartDelaySecondsMaximum,
            config => config.CompletedMediaVerificationStartDelaySeconds, (config, value) => config.CompletedMediaVerificationStartDelaySeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.CompletedMediaVerificationReadMiBPerMinute), "budgets.verificationReadBudget",
            Config.CompletedMediaVerificationReadMiBPerMinuteDefault, Config.CompletedMediaVerificationReadMiBPerMinuteMinimum,
            Config.CompletedMediaVerificationReadMiBPerMinuteMaximum,
            config => config.CompletedMediaVerificationReadMiBPerMinute, (config, value) => config.CompletedMediaVerificationReadMiBPerMinute = value,
            "settings.unitMiBPerMinute");
        AddCatalogLimitRow(nameof(Config.FolderSourceHashReadMiBPerMinute), "budgets.folderSourceReadBudget",
            Config.FolderSourceHashReadMiBPerMinuteDefault, Config.FolderSourceHashReadMiBPerMinuteMinimum,
            Config.FolderSourceHashReadMiBPerMinuteMaximum,
            config => config.FolderSourceHashReadMiBPerMinute, (config, value) => config.FolderSourceHashReadMiBPerMinute = value,
            "settings.unitMiBPerMinute", before: FolderSourceBackgroundHashingRow);
        AddCatalogLimitRow(nameof(Config.HostRecoverySeconds), "budgets.hostRecoverySeconds",
            Config.HostRecoverySecondsDefault, Config.HostRecoverySecondsMinimum, Config.HostRecoverySecondsMaximum,
            config => config.HostRecoverySeconds, (config, value) => config.HostRecoverySeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.HttpHeaderDeadlineSeconds), "budgets.httpHeaderDeadline",
            Config.HttpHeaderDeadlineDefaultSeconds, Config.HttpDeadlineMinimumSeconds, Config.HttpHeaderDeadlineMaximumSeconds,
            config => config.HttpHeaderDeadlineSeconds, (config, value) => config.HttpHeaderDeadlineSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.HttpOverallDeadlineSeconds), "budgets.httpOverallDeadline",
            Config.HttpOverallDeadlineDefaultSeconds, Config.HttpDeadlineMinimumSeconds, Config.HttpOverallDeadlineMaximumSeconds,
            config => config.HttpOverallDeadlineSeconds, (config, value) => config.HttpOverallDeadlineSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.HttpBodyIdleDeadlineSeconds), "budgets.httpBodyIdleDeadline",
            Config.HttpBodyIdleDeadlineDefaultSeconds, Config.HttpDeadlineMinimumSeconds, Config.HttpBodyIdleDeadlineMaximumSeconds,
            config => config.HttpBodyIdleDeadlineSeconds, (config, value) => config.HttpBodyIdleDeadlineSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.HostBackoffStartSeconds), "budgets.hostBackoffStart",
            Downloader.DownloadQueue.HostBackoffStartDefaultSeconds, Downloader.DownloadQueue.HostBackoffStartMinSeconds,
            Downloader.DownloadQueue.HostBackoffStartMaxSeconds, config => config.HostBackoffStartSeconds,
            (config, value) => config.HostBackoffStartSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.HostBackoffCapSeconds), "budgets.hostBackoffCap",
            Downloader.DownloadQueue.HostBackoffCapDefaultSeconds, Downloader.DownloadQueue.HostBackoffCapMinSeconds,
            Downloader.DownloadQueue.HostBackoffCapMaxSeconds, config => config.HostBackoffCapSeconds,
            (config, value) => config.HostBackoffCapSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.HostBackoffQuietMinutes), "budgets.hostBackoffQuiet",
            Downloader.DownloadQueue.HostBackoffQuietDefaultMinutes, Downloader.DownloadQueue.HostBackoffQuietMinMinutes,
            Downloader.DownloadQueue.HostBackoffQuietMaxMinutes, config => config.HostBackoffQuietMinutes,
            (config, value) => config.HostBackoffQuietMinutes = value, "settings.unitMinutes");
        AddCatalogLimitRow(nameof(Config.TargetGateRecheckSeconds), "budgets.targetGateRecheckSeconds",
            Config.TargetGateRecheckSecondsDefault, Config.TargetGateRecheckSecondsMinimum, Config.TargetGateRecheckSecondsMaximum,
            config => config.TargetGateRecheckSeconds, (config, value) => config.TargetGateRecheckSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.TargetGateMaximumTargets), "budgets.targetGateMaximumTargets",
            Config.TargetGateMaximumTargetsDefault, Config.TargetGateMaximumTargetsMinimum, Config.TargetGateMaximumTargetsMaximum,
            config => config.TargetGateMaximumTargets, (config, value) => config.TargetGateMaximumTargets = value);
        AddCatalogLimitRow(nameof(Config.FollowUpJitterSeconds), "budgets.followUpJitterSeconds",
            Config.FollowUpJitterSecondsDefault, Config.FollowUpJitterSecondsMinimum, Config.FollowUpJitterSecondsMaximum,
            config => config.FollowUpJitterSeconds, (config, value) => config.FollowUpJitterSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.SqliteArchiveCacheMiB), "budgets.sqliteArchiveCacheMiB",
            Config.SqliteArchiveCacheMiBDefault, Config.SqliteArchiveCacheMiBMinimum, Config.SqliteArchiveCacheMiBMaximum,
            config => config.SqliteArchiveCacheMiB, (config, value) => config.SqliteArchiveCacheMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.SqliteWorkCacheMiB), "budgets.sqliteWorkCacheMiB",
            Config.SqliteWorkCacheMiBDefault, Config.SqliteWorkCacheMiBMinimum, Config.SqliteWorkCacheMiBMaximum,
            config => config.SqliteWorkCacheMiB, (config, value) => config.SqliteWorkCacheMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.SqliteMmapMiB), "budgets.sqliteMmapMiB",
            Config.SqliteMmapMiBDefault, Config.SqliteMmapMiBMinimum, Config.SqliteMmapMiBMaximum,
            config => config.SqliteMmapMiB, (config, value) => config.SqliteMmapMiB = value, "settings.unitMiB");
        AddCatalogLimitRow(nameof(Config.SqliteWalCheckpointMiB), "budgets.sqliteWalCheckpointMiB",
            Config.SqliteWalCheckpointMiBDefault, Config.SqliteWalCheckpointMiBMinimum, Config.SqliteWalCheckpointMiBMaximum,
            config => config.SqliteWalCheckpointMiB, (config, value) => config.SqliteWalCheckpointMiB = value, "settings.unitMiB");
        // f-H3: shell feedback pacing — toast durations and the tile hover preview of media, Booru and inspector.
        AddCatalogLimitRow(nameof(Config.ToastActionSeconds), "budgets.toastActionSeconds",
            Config.ToastActionSecondsDefault, Config.ToastActionSecondsMinimum, Config.ToastActionSecondsMaximum,
            config => config.ToastActionSeconds, (config, value) => config.ToastActionSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.ToastMinimumSeconds), "budgets.toastMinimumSeconds",
            Config.ToastMinimumSecondsDefault, Config.ToastMinimumSecondsMinimum, Config.ToastMinimumSecondsMaximum,
            config => config.ToastMinimumSeconds, (config, value) => config.ToastMinimumSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.ToastMaximumSeconds), "budgets.toastMaximumSeconds",
            Config.ToastMaximumSecondsDefault, Config.ToastMaximumSecondsMinimum, Config.ToastMaximumSecondsMaximum,
            config => config.ToastMaximumSeconds, (config, value) => config.ToastMaximumSeconds = value, "settings.unitSeconds");
        AddCatalogLimitRow(nameof(Config.TileHoverDelayMilliseconds), "budgets.tileHoverDelayMilliseconds",
            Config.TileHoverDelayMillisecondsDefault, Config.TileHoverDelayMillisecondsMinimum, Config.TileHoverDelayMillisecondsMaximum,
            config => config.TileHoverDelayMilliseconds, (config, value) => config.TileHoverDelayMilliseconds = value, "settings.unitMilliseconds");
        AddCatalogLimitRow(nameof(Config.TileHoverMaximumEdgePixels), "budgets.tileHoverMaximumEdgePixels",
            Config.TileHoverMaximumEdgePixelsDefault, Config.TileHoverMaximumEdgePixelsMinimum, Config.TileHoverMaximumEdgePixelsMaximum,
            config => config.TileHoverMaximumEdgePixels, (config, value) => config.TileHoverMaximumEdgePixels = value, "settings.unitPixels");
        AddCatalogLimitRow(nameof(Config.GridArrowDebounceMilliseconds), "budgets.gridArrowDebounceMilliseconds",
            Config.GridArrowDebounceMillisecondsDefault, Config.GridArrowDebounceMillisecondsMinimum, Config.GridArrowDebounceMillisecondsMaximum,
            config => config.GridArrowDebounceMilliseconds, (config, value) => config.GridArrowDebounceMilliseconds = value, "settings.unitMilliseconds");
        AddCatalogLimitRow(nameof(Config.MascotFileLimitKiB), "budgets.mascotFileLimitKiB",
            Config.MascotFileLimitKiBDefault, Config.MascotFileLimitKiBMinimum, Config.MascotFileLimitKiBMaximum,
            config => config.MascotFileLimitKiB, (config, value) => config.MascotFileLimitKiB = value, "settings.unitKiB",
            host: LimitsMascotRows, scope: SettingsResetScope.LimitsMascot);
        AddCatalogLimitRow(nameof(Config.MascotSourceEdgePx), "budgets.mascotSourceEdgePx",
            Config.MascotSourceEdgePxDefault, Config.MascotSourceEdgePxMinimum, Config.MascotSourceEdgePxMaximum,
            config => config.MascotSourceEdgePx, (config, value) => config.MascotSourceEdgePx = value, "settings.unitPixels",
            host: LimitsMascotRows, scope: SettingsResetScope.LimitsMascot);
        UpdateCatalogLimitTexts();
    }

    private void AddCatalogToggleRow(string name, string key, bool defaultValue, Func<Config, bool> read, Action<Config, bool> write,
        Panel? host = null, SettingsResetScope scope = SettingsResetScope.LimitsBackgroundPolicy)
    {
        ToggleSwitch input = new()
        {
            Name = name + "Input", OnContent = null, OffContent = null,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        input.PropertyChanged += (_, change) =>
        {
            if (_isClosed || change.Property != ToggleButton.IsCheckedProperty) return;
            _draftRevision++;
            RetireSavedStatus();
            // The same signal the numeric rows send: the "(1 changed)" counter and the R6 group sweep follow a toggle too.
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        };
        TextBlock label = new() { Classes = { "workspace-field-label" }, TextWrapping = TextWrapping.Wrap };
        TextBlock hint = new() { Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap };
        TextBlock tooltip = new() { MaxWidth = 360, TextWrapping = TextWrapping.Wrap };
        ToolTip.SetTip(input, tooltip);
        AutomationProperties.SetAutomationId(input, input.Name);
        AutomationProperties.SetLabeledBy(input, label);
        (host ?? SettingsBackgroundPolicyBody).Children.Add(SettingsRowFactory.Create([label, hint], input));
        _catalogToggleRows.Add(new(input, label, hint, tooltip, key, defaultValue, read, write, scope));
    }

    private void AddCatalogLimitRow(string name, string key, int defaultValue, int minimum, int maximum,
        Func<Config, int> read, Action<Config, int> write, string unitKey = "settings.unitCount",
        Control? before = null, Panel? host = null, SettingsResetScope? scope = null, string? hintKey = null)
    {
        SettingsNumberInput input = new() { Name = name + "Input", Minimum = minimum, Maximum = maximum };
        input.PropertyChanged += (_, change) =>
        {
            if (_isClosed || (change.Property != NumericUpDown.TextProperty && change.Property != NumericUpDown.ValueProperty)) return;
            _draftRevision++;
            RetireSavedStatus();
            _destinationWait?.Cancel();
            _destinationStatus = null;
            NotifyDestinationPreviewChanged();
            NotifyDestinationStatusChanged();
        };
        TextBlock label = new() { Classes = { "workspace-field-label" }, TextWrapping = TextWrapping.Wrap };
        TextBlock hint = new() { Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap };
        TextBlock tooltip = new() { MaxWidth = 360, TextWrapping = TextWrapping.Wrap };
        TextBlock error = new()
        {
            Name = input.Name + "Error", Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false
        };
        ToolTip.SetTip(input, tooltip);
        AutomationProperties.SetAutomationId(input, input.Name);
        AutomationProperties.SetLabeledBy(input, label);
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        StackPanel editor = new() { Spacing = 4, Children = { input, error } };
        TextBlock range = new() { Classes = { "workspace-help", "settings-limit-range", "tnum" }, TextWrapping = TextWrapping.Wrap };
        Border row = SettingsRowFactory.Create([label, hint, range], editor);
        if (before != null)
        {
            Controls rows = ((Panel)before.Parent!).Children;
            rows.Insert(rows.IndexOf(before), row);
        }
        else (host ?? SettingsBackgroundPolicyBody).Children.Add(row);
        SettingsResetScope groupScope = scope ?? (before == FolderSourceBackgroundHashingRow
            ? SettingsResetScope.LimitsFolderSources : SettingsResetScope.LimitsBackgroundPolicy);
        _catalogLimitRows.Add(new(input, label, hint, range, tooltip, error, key, hintKey ?? key + "Hint", defaultValue, minimum, maximum, read, write, unitKey, groupScope));
    }

    private void ResetCatalogRows(SettingsResetScope scope, Config config)
    {
        foreach (LimitRow row in _catalogLimitRows.Where(row => row.GroupScope == scope))
        {
            ResetNumber(row.Input, row.Read(config));
            ClearResetNumberError(row.Input);
        }
        foreach (ToggleRow row in _catalogToggleRows.Where(row => row.GroupScope == scope))
            row.Input.IsChecked = row.Read(config);
    }

    private void UpdateCatalogLimitTexts()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(WideSidebarLayoutLabel)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(BooruDetailLimitsLabel)));
        foreach (LimitRow row in _catalogLimitRows)
        {
            row.Label.Text = Texts.T(row.Key);
            string? unit = row.UnitKey switch
            {
                "settings.unitKiB" => "KiB",
                "settings.unitMiB" => "MiB",
                "settings.unitGiB" => "GiB",
                "settings.unitDip" => "DIP",
                "settings.unitPercent" => "%",
                "settings.unitMilliseconds" => "ms",
                "settings.unitSeconds" => "s",
                "settings.unitMinutes" => "min",
                "settings.unitPixels" => "px",
                _ => null
            };
            row.Hint.Text = Texts.T(row.HintKey, row.Default, row.Minimum, row.Maximum);
            row.Hint.IsVisible = row.HintKey is not ("settings.booruDetails.range" or "budgets.themeRange");
            row.Range.Text = DefaultAndRange(row.Default, row.Minimum, row.Maximum, unit);
            row.Tooltip.Text = row.Hint.IsVisible ? row.Hint.Text + Environment.NewLine + row.Range.Text : row.Range.Text;
            AutomationProperties.SetName(row.Input, row.Label.Text);
        }
        foreach (ToggleRow row in _catalogToggleRows)
        {
            row.Label.Text = Texts.T(row.Key);
            row.Hint.Text = Texts.T(row.Key + "Hint");
            row.Tooltip.Text = row.Hint.Text;
            AutomationProperties.SetName(row.Input, row.Label.Text);
            AutomationProperties.SetHelpText(row.Input, row.Hint.Text);
        }
        UpdateCatalogLimitHelp();
    }

    private void UpdateCatalogLimitHelp()
    {
        foreach (LimitRow row in _catalogLimitRows)
            AutomationProperties.SetHelpText(row.Input, FieldHelp(row.Input.Name!,
                row.UnitKey == "settings.unitCount" ? row.Tooltip.Text! : Texts.T(row.UnitKey) + ". " + row.Tooltip.Text!));
    }

    private TextBlock? CatalogLimitError(string name) => _catalogLimitRows.FirstOrDefault(row => row.Error.Name == name)?.Error;

    private IEnumerable<DefaultSetting> CatalogLimitDefaults() => _catalogLimitRows.Select(row =>
        Number(row.Input, () => row.Input.Value, value => row.Input.Value = value, config => row.Read(config)))
        .Concat(_catalogToggleRows.Select(row =>
            Flag(row.Input, () => row.Input.IsChecked == true, value => row.Input.IsChecked = value, config => row.Read(config)))).Select(WithWideSidebarReset);

    private DefaultSetting WithWideSidebarReset(DefaultSetting setting)
    {
        if (setting.Input is not ("WideSidebarAutoOpenInput" or "WideSidebarThresholdInput")) return setting;
        return setting with
        {
            IsAtDefault = defaults => setting.IsAtDefault(defaults) && (_wideSidebarReset || !_config.HasWideSidebarChoices),
            Apply = defaults =>
            {
                _wideSidebarReset = true;
                setting.Apply(defaults);
            }
        };
    }

    private decimal? _archiveTagFilterTagsPerList = Config.ArchiveTagFilterTagsPerListDefault;
    public decimal? ArchiveTagFilterTagsPerList { get => _archiveTagFilterTagsPerList; set => SetField(ref _archiveTagFilterTagsPerList, value, nameof(ArchiveTagFilterTagsPerList)); }
    public decimal ArchiveTagFilterTagsPerListMinimum => Config.ArchiveTagFilterTagsPerListMinimum;
    public decimal ArchiveTagFilterTagsPerListMaximum => Config.ArchiveTagFilterTagsPerListMaximum;
    public string ArchiveTagFilterTagsPerListLabel => Texts.T("budgets.archiveTagFilterTagsPerList");
    public string ArchiveTagFilterTagsPerListHint => Texts.T("budgets.archiveTagFilterTagsPerListHint", Config.ArchiveTagFilterTagsPerListDefault, Config.ArchiveTagFilterTagsPerListMinimum, Config.ArchiveTagFilterTagsPerListMaximum);
    public string ArchiveTagFilterTagsPerListHelp => FieldHelp(nameof(ArchiveTagFilterTagsPerListInput), Texts.T("settings.unitCount") + ". " + ArchiveTagFilterTagsPerListHint);

    private decimal? _urlTextExportLimitMiB = Config.UrlTextExportLimitMiBDefault;
    public decimal? UrlTextExportLimitMiB { get => _urlTextExportLimitMiB; set => SetField(ref _urlTextExportLimitMiB, value, nameof(UrlTextExportLimitMiB)); }
    public decimal UrlTextExportLimitMiBMinimum => Config.UrlTextExportLimitMiBMinimum;
    public decimal UrlTextExportLimitMiBMaximum => Config.UrlTextExportLimitMiBMaximum;
    public string UrlTextExportLimitMiBLabel => Texts.T("budgets.urlTextExportLimitMiB");
    public string UrlTextExportLimitMiBHint => Texts.T("budgets.urlTextExportLimitMiBHint", Config.UrlTextExportLimitMiBDefault, Config.UrlTextExportLimitMiBMinimum, Config.UrlTextExportLimitMiBMaximum);
    public string UrlTextExportLimitMiBHelp => FieldHelp(nameof(UrlTextExportLimitMiBInput), Texts.T("settings.unitMiB") + ". " + UrlTextExportLimitMiBHint);

    private decimal? _exportHistorySizeMiB = Config.ExportHistorySizeMiBDefault;
    public decimal? ExportHistorySizeMiB { get => _exportHistorySizeMiB; set => SetField(ref _exportHistorySizeMiB, value, nameof(ExportHistorySizeMiB)); }
    public decimal ExportHistorySizeMiBMinimum => Config.ExportHistorySizeMiBMinimum;
    public decimal ExportHistorySizeMiBMaximum => Config.ExportHistorySizeMiBMaximum;
    public string ExportHistorySizeMiBLabel => Texts.T("budgets.exportHistorySizeMiB");
    public string ExportHistorySizeMiBHint => Texts.T("budgets.exportHistorySizeMiBHint", Config.ExportHistorySizeMiBDefault, Config.ExportHistorySizeMiBMinimum, Config.ExportHistorySizeMiBMaximum);
    public string ExportHistorySizeMiBHelp => FieldHelp(nameof(ExportHistorySizeMiBInput), Texts.T("settings.unitMiB") + ". " + ExportHistorySizeMiBHint);

    private decimal? _exportHistoryEntryLimit = Config.ExportHistoryEntryLimitDefault;
    public decimal? ExportHistoryEntryLimit { get => _exportHistoryEntryLimit; set => SetField(ref _exportHistoryEntryLimit, value, nameof(ExportHistoryEntryLimit)); }
    public decimal ExportHistoryEntryLimitMinimum => Config.ExportHistoryEntryLimitMinimum;
    public decimal ExportHistoryEntryLimitMaximum => Config.ExportHistoryEntryLimitMaximum;
    public string ExportHistoryEntryLimitLabel => Texts.T("budgets.exportHistoryEntryLimit");
    public string ExportHistoryEntryLimitHint => Texts.T("budgets.exportHistoryEntryLimitHint", Config.ExportHistoryEntryLimitDefault, Config.ExportHistoryEntryLimitMinimum, Config.ExportHistoryEntryLimitMaximum);
    public string ExportHistoryEntryLimitHelp => FieldHelp(nameof(ExportHistoryEntryLimitInput), Texts.T("settings.unitCount") + ". " + ExportHistoryEntryLimitHint);

    private decimal? _boardAdmissionSizeMiB = Config.BoardAdmissionSizeMiBDefault;
    public decimal? BoardAdmissionSizeMiB { get => _boardAdmissionSizeMiB; set => SetField(ref _boardAdmissionSizeMiB, value, nameof(BoardAdmissionSizeMiB)); }
    public decimal BoardAdmissionSizeMiBMinimum => Config.BoardAdmissionSizeMiBMinimum;
    public decimal BoardAdmissionSizeMiBMaximum => Config.BoardAdmissionSizeMiBMaximum;
    public string BoardAdmissionSizeMiBLabel => Texts.T("budgets.boardAdmissionSizeMiB");
    public string BoardAdmissionSizeMiBHint => Texts.T("budgets.boardAdmissionSizeMiBHint", Config.BoardAdmissionSizeMiBDefault, Config.BoardAdmissionSizeMiBMinimum, Config.BoardAdmissionSizeMiBMaximum);
    public string BoardAdmissionSizeMiBHelp => FieldHelp(nameof(BoardAdmissionSizeMiBInput), Texts.T("settings.unitMiB") + ". " + BoardAdmissionSizeMiBHint);

    private decimal? _slashTagSuggestionCount = Config.SlashTagSuggestionCountDefault;
    public decimal? SlashTagSuggestionCount { get => _slashTagSuggestionCount; set => SetField(ref _slashTagSuggestionCount, value, nameof(SlashTagSuggestionCount)); }
    public decimal SlashTagSuggestionCountMinimum => Config.SlashTagSuggestionCountMinimum;
    public decimal SlashTagSuggestionCountMaximum => Config.SlashTagSuggestionCountMaximum;
    public string SlashTagSuggestionCountLabel => Texts.T("budgets.slashTagSuggestionCount");
    public string SlashTagSuggestionCountHint => Texts.T("budgets.slashTagSuggestionCountHint", Config.SlashTagSuggestionCountDefault, Config.SlashTagSuggestionCountMinimum, Config.SlashTagSuggestionCountMaximum);
    public string SlashTagSuggestionCountHelp => FieldHelp(nameof(SlashTagSuggestionCountInput), Texts.T("settings.unitCount") + ". " + SlashTagSuggestionCountHint);

    private decimal? _videoScrubCacheLimitMiB = Config.VideoScrubCacheLimitMiBDefault;
    public decimal? VideoScrubCacheLimitMiB { get => _videoScrubCacheLimitMiB; set => SetField(ref _videoScrubCacheLimitMiB, value, nameof(VideoScrubCacheLimitMiB)); }
    public decimal VideoScrubCacheLimitMiBMinimum => Config.VideoScrubCacheLimitMiBMinimum;
    public decimal VideoScrubCacheLimitMiBMaximum => Config.VideoScrubCacheLimitMiBMaximum;
    public string VideoScrubCacheLimitMiBLabel => Texts.T("budgets.videoScrubCacheMiB");
    public string VideoScrubCacheLimitMiBHint => Texts.T("budgets.videoScrubCacheMiBHint", Config.VideoScrubCacheLimitMiBDefault, Config.VideoScrubCacheLimitMiBMinimum, Config.VideoScrubCacheLimitMiBMaximum);
    public string VideoScrubCacheLimitMiBHelp => FieldHelp(nameof(VideoScrubCacheLimitMiBInput), Texts.T("settings.unitMiB") + ". " + VideoScrubCacheLimitMiBHint);

    private bool _shrinkWindowForBarebones;
    public bool ShrinkWindowForBarebones { get => _shrinkWindowForBarebones; set => SetField(ref _shrinkWindowForBarebones, value, nameof(ShrinkWindowForBarebones)); }
    public string ShrinkWindowForBarebonesLabel => Texts.T("settings.shrinkWindowForBarebones");
    public string ShrinkWindowForBarebonesHint => Texts.T("settings.shrinkWindowForBarebonesHint");

    private void LoadLimitsDraft(Config config)
    {
        _wideSidebarReset = false;
        LoadLimitNumbersDraft(config);
        LoadBoardSuggestionDraft(config);
        ShrinkWindowForBarebones = config.ShrinkWindowForBarebones;
    }

    // Separate category resets must not reset the Interface switch with the storage limits.
    private void LoadLimitNumbersDraft(Config config, bool includeDownloads = true)
    {
        if (_catalogLimitRows.Count == 0) InitializeCatalogLimitRows();
        foreach (LimitRow row in _catalogLimitRows)
            if (includeDownloads || row.GroupScope != SettingsResetScope.DownloadsPerformance)
                ResetNumber(row.Input, row.Read(config));
        foreach (ToggleRow row in _catalogToggleRows) row.Input.IsChecked = row.Read(config);
        ArchiveTagFilterTagsPerList = config.ArchiveTagFilterTagsPerList;
        ResetNumber(ArchiveTagFilterTagsPerListInput, config.ArchiveTagFilterTagsPerList);
        UrlTextExportLimitMiB = config.UrlTextExportLimitMiB;
        ResetNumber(UrlTextExportLimitMiBInput, config.UrlTextExportLimitMiB);
        ExportHistorySizeMiB = config.ExportHistorySizeMiB;
        ResetNumber(ExportHistorySizeMiBInput, config.ExportHistorySizeMiB);
        ExportHistoryEntryLimit = config.ExportHistoryEntryLimit;
        ResetNumber(ExportHistoryEntryLimitInput, config.ExportHistoryEntryLimit);
        BoardAdmissionSizeMiB = config.BoardAdmissionSizeMiB;
        ResetNumber(BoardAdmissionSizeMiBInput, config.BoardAdmissionSizeMiB);
        SlashTagSuggestionCount = config.SlashTagSuggestionCount;
        ResetNumber(SlashTagSuggestionCountInput, config.SlashTagSuggestionCount);
        VideoScrubCacheLimitMiB = config.VideoScrubCacheLimitMiB;
        ResetNumber(VideoScrubCacheLimitMiBInput, config.VideoScrubCacheLimitMiB);
    }

    private void ApplyLimitsDraft(Config candidate)
    {
        foreach (LimitRow row in _catalogLimitRows)
            row.Write(candidate, GetInteger(row.Input.Value, row.Label.Text!, row.Minimum, row.Maximum));
        foreach (ToggleRow row in _catalogToggleRows)
            row.Write(candidate, row.Input.IsChecked == true);
        candidate.WideSidebarResetRequested = _wideSidebarReset;
        if (_wideSidebarReset) candidate.ResetWideSidebarChoices();
        candidate.ArchiveTagFilterTagsPerList = GetInteger(ArchiveTagFilterTagsPerList, ArchiveTagFilterTagsPerListLabel, Config.ArchiveTagFilterTagsPerListMinimum, Config.ArchiveTagFilterTagsPerListMaximum);
        candidate.UrlTextExportLimitMiB = GetInteger(UrlTextExportLimitMiB, UrlTextExportLimitMiBLabel, Config.UrlTextExportLimitMiBMinimum, Config.UrlTextExportLimitMiBMaximum);
        candidate.ExportHistorySizeMiB = GetInteger(ExportHistorySizeMiB, ExportHistorySizeMiBLabel, Config.ExportHistorySizeMiBMinimum, Config.ExportHistorySizeMiBMaximum);
        candidate.ExportHistoryEntryLimit = GetInteger(ExportHistoryEntryLimit, ExportHistoryEntryLimitLabel, Config.ExportHistoryEntryLimitMinimum, Config.ExportHistoryEntryLimitMaximum);
        candidate.BoardAdmissionSizeMiB = GetInteger(BoardAdmissionSizeMiB, BoardAdmissionSizeMiBLabel, Config.BoardAdmissionSizeMiBMinimum, Config.BoardAdmissionSizeMiBMaximum);
        candidate.SlashTagSuggestionCount = GetInteger(SlashTagSuggestionCount, SlashTagSuggestionCountLabel, Config.SlashTagSuggestionCountMinimum, Config.SlashTagSuggestionCountMaximum);
        candidate.VideoScrubCacheLimitMiB = GetInteger(VideoScrubCacheLimitMiB, VideoScrubCacheLimitMiBLabel, Config.VideoScrubCacheLimitMiBMinimum, Config.VideoScrubCacheLimitMiBMaximum);
        ApplyBoardSuggestionDraft(candidate);
        candidate.ShrinkWindowForBarebones = ShrinkWindowForBarebones;
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> LimitsNumericFields()
    {
        foreach (LimitRow row in _catalogLimitRows)
            yield return (row.Input, row.Input.Value, row.Label.Text!, Texts.T(row.UnitKey), row.Minimum, row.Maximum, true);
        yield return (ArchiveTagFilterTagsPerListInput, ArchiveTagFilterTagsPerList, ArchiveTagFilterTagsPerListLabel, Texts.T("settings.unitCount"), Config.ArchiveTagFilterTagsPerListMinimum, Config.ArchiveTagFilterTagsPerListMaximum, true);
        yield return (UrlTextExportLimitMiBInput, UrlTextExportLimitMiB, UrlTextExportLimitMiBLabel, Texts.T("settings.unitMiB"), Config.UrlTextExportLimitMiBMinimum, Config.UrlTextExportLimitMiBMaximum, true);
        yield return (ExportHistorySizeMiBInput, ExportHistorySizeMiB, ExportHistorySizeMiBLabel, Texts.T("settings.unitMiB"), Config.ExportHistorySizeMiBMinimum, Config.ExportHistorySizeMiBMaximum, true);
        yield return (ExportHistoryEntryLimitInput, ExportHistoryEntryLimit, ExportHistoryEntryLimitLabel, Texts.T("settings.unitCount"), Config.ExportHistoryEntryLimitMinimum, Config.ExportHistoryEntryLimitMaximum, true);
        yield return (BoardAdmissionSizeMiBInput, BoardAdmissionSizeMiB, BoardAdmissionSizeMiBLabel, Texts.T("settings.unitMiB"), Config.BoardAdmissionSizeMiBMinimum, Config.BoardAdmissionSizeMiBMaximum, true);
        yield return (SlashTagSuggestionCountInput, SlashTagSuggestionCount, SlashTagSuggestionCountLabel, Texts.T("settings.unitCount"), Config.SlashTagSuggestionCountMinimum, Config.SlashTagSuggestionCountMaximum, true);
        yield return (VideoScrubCacheLimitMiBInput, VideoScrubCacheLimitMiB, VideoScrubCacheLimitMiBLabel, Texts.T("settings.unitMiB"), Config.VideoScrubCacheLimitMiBMinimum, Config.VideoScrubCacheLimitMiBMaximum, true);
    }

    private static readonly string[] LimitsHelpProperties =
    [
        nameof(ArchiveTagFilterTagsPerListHelp),
        nameof(UrlTextExportLimitMiBHelp),
        nameof(ExportHistorySizeMiBHelp),
        nameof(ExportHistoryEntryLimitHelp),
        nameof(BoardAdmissionSizeMiBHelp),
        nameof(SlashTagSuggestionCountHelp),
        nameof(VideoScrubCacheLimitMiBHelp),
    ];

    private void NotifyLimitsHelpChanged()
    {
        Raise(LimitsHelpProperties);
        UpdateBoardSuggestionHelp();
        UpdateCatalogLimitHelp();
    }

    private void RaiseLimitsTextsChanged()
    {
        UpdateBoardSuggestionTexts();
        UpdateCatalogLimitTexts();
        Raise(new[]
        {
            nameof(CatalogsGroupLabel), nameof(ArchiveIndexGroupLabel),
            nameof(BackgroundPolicyGroupLabel), nameof(BackgroundPolicyGroupIntro),
            nameof(ProductionWorkersHint), nameof(WorkerIdleMinutesHint),
            nameof(SourceHeapMiBHint), nameof(FilterHeapMiBHint),
            nameof(ArchiveTagFilterTagsPerListLabel), nameof(ArchiveTagFilterTagsPerListHint),
            nameof(UrlTextExportLimitMiBLabel), nameof(UrlTextExportLimitMiBHint),
            nameof(ExportHistorySizeMiBLabel), nameof(ExportHistorySizeMiBHint),
            nameof(ExportHistoryEntryLimitLabel), nameof(ExportHistoryEntryLimitHint),
            nameof(BoardAdmissionSizeMiBLabel), nameof(BoardAdmissionSizeMiBHint),
            nameof(SlashTagSuggestionCountLabel), nameof(SlashTagSuggestionCountHint),
            nameof(VideoScrubCacheLimitMiBLabel), nameof(VideoScrubCacheLimitMiBHint),
            nameof(ShrinkWindowForBarebonesLabel), nameof(ShrinkWindowForBarebonesHint)
        }.Concat(LimitsHelpProperties));
    }
}
