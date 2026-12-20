using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Boards.Base;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Taggers;
using MeowChan.Storage;
using MeowChan.Tags;
using Serilog;

namespace MeowChan;

public partial class Config
{
    // Use the persisted representation before converters or migrations can hide a correction.
    // Missing keys still follow the normal defaults and migration rules.
    private readonly record struct NumericRange(double Minimum, double Maximum, bool Fractional = false, bool Nullable = false, bool ZeroIsAutomatic = false)
    {
        internal bool HasInvalidType(JsonElement value) => value.ValueKind != JsonValueKind.Number
            || (!Fractional && value.GetRawText().AsSpan().IndexOfAny('.', 'e', 'E') >= 0);

        internal bool TryCorrect(JsonElement value, out JsonNode? corrected)
        {
            corrected = null;
            if (value.ValueKind == JsonValueKind.Null && Nullable) return false;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number)) return true;
            if (ZeroIsAutomatic && number <= 0)
                return !value.TryGetInt64(out long integer) || integer != 0;
            if (number < Minimum || number > Maximum)
            {
                double clamped = Math.Clamp(number, Minimum, Maximum);
                corrected = Fractional ? JsonValue.Create(clamped) : JsonValue.Create((long)clamped);
                return true;
            }
            return !Fractional && !value.TryGetInt64(out _);
        }
    }

    private static readonly Lazy<JsonObject> NumericDefaults = new(() =>
        JsonSerializer.SerializeToNode(new Config(), ConfigJsonContext.Default.Config)!.AsObject());

    private static readonly Dictionary<string, NumericRange> NumericRanges = new(StringComparer.Ordinal)
    {
        [nameof(ActivePreviewMiB)] = new(ActivePreviewMiBMinimum, ActivePreviewMiBMaximum),
        [nameof(AdaptiveRecheckMaximumSeconds)] = new(AdaptiveRecheckSettings.MinimumSeconds, AdaptiveRecheckSettings.MaximumSeconds),
        [nameof(AdaptiveRecheckMinimumSeconds)] = new(AdaptiveRecheckSettings.MinimumSeconds, AdaptiveRecheckSettings.MaximumSeconds),
        [nameof(AdaptiveRecheckStartSeconds)] = new(AdaptiveRecheckSettings.MinimumSeconds, AdaptiveRecheckSettings.MaximumSeconds),
        [nameof(AdmissionDuplicateLinkLimit)] = new(AdmissionDuplicateLinkLimitMinimum, AdmissionDuplicateLinkLimitMaximum),
        [nameof(AdmissionRevealMilliseconds)] = new(AdmissionRevealMillisecondsMinimum, AdmissionRevealMillisecondsMaximum),
        [nameof(ArchiveIndexRetryMaxSeconds)] = new(Gallery.ArchiveIndexSession.RetryMinSeconds, Gallery.ArchiveIndexSession.RetryMaxSeconds),
        [nameof(ArchiveInventoryCacheKiB)] = new(MediaInventorySweep.ArchiveDirectoryCursor.LimitMinimumKiB, MediaInventorySweep.ArchiveDirectoryCursor.LimitMaximumKiB),
        [nameof(ArchiveLocalFileCheckPageSize)] = new(DialogPageLimitMinimum, DialogPageLimitMaximum),
        [nameof(ArchivePageSize)] = new(ArchivePageSizeMinimum, ArchivePageSizeMaximum),
        [nameof(ArchiveSplitWidth)] = new(ArchiveSplitWidthMinimum, ArchiveSplitWidthMaximum, Fractional: true),
        [nameof(ArchiveTagFilterTagsPerList)] = new(ArchiveTagFilterTagsPerListMinimum, ArchiveTagFilterTagsPerListMaximum),
        [nameof(ArchiveThreadPreviewSize)] = new(ArchiveThreadPreviewSizeMinimum, ArchiveThreadPreviewSizeMaximum),
        [nameof(AudioProbeCacheEntries)] = new(AudioProbeCacheEntriesMinimum, AudioProbeCacheEntriesMaximum),
        [nameof(AudioProbeCacheLimitMiB)] = new(AudioProbeCacheLimitMiBMinimum, AudioProbeCacheLimitMiBMaximum),
        [nameof(BackgroundDecodeMiB)] = new(BackgroundDecodeMiBMinimum, BackgroundDecodeMiBMaximum),
        [nameof(BackgroundOriginalMiB)] = new(BackgroundOriginalMiBMinimum, BackgroundOriginalMiBMaximum),
        [nameof(BandwidthLimiter)] = new(BandwidthLimiterMinimumBytes, BandwidthLimiterMaximumBytes),
        [nameof(BoardAdmissionSizeMiB)] = new(BoardAdmissionSizeMiBMinimum, BoardAdmissionSizeMiBMaximum),
        [nameof(BoardArchiveCacheLimit)] = new(BoardArchiveCacheLimitMinimum, BoardArchiveCacheLimitMaximum),
        [nameof(BoardSuggestionLimit)] = new(BoardSuggestionLimitMinimum, BoardSuggestionLimitMaximum),
        [nameof(BoardSuggestionMinThreads)] = new(BoardSuggestionMinThreadsMinimum, BoardSuggestionMinThreadsMaximum),
        [nameof(BoardSuggestionScanThreads)] = new(BoardSuggestionScanThreadsMinimum, BoardSuggestionScanThreadsMaximum),
        [nameof(BoardWatcherIntervalMinutes)] = new(BoardWatcherIntervalMinutesMinimum, BoardWatcherIntervalMinutesMaximum),
        [nameof(BooruActiveTabPreviewKiB)] = new(BooruActiveTabPreviewKiBMinimum, BooruActiveTabPreviewKiBMaximum),
        [nameof(BooruCatalogLimitMiB)] = new(BooruCatalogMinimumLimitMiB, BooruCatalogMaximumLimitMiB),
        [nameof(BooruClosedTabsDepth)] = new(BooruClosedTabsDepthMinimum, BooruClosedTabsDepthMaximum),
        [nameof(BooruGalleryCacheMiB)] = new(BooruGalleryCacheMiBMinimum, BooruGalleryCacheMiBMaximum),
        [nameof(BooruGalleryDockHeight)] = new(BooruGalleryDockHeightMinimum, BooruGalleryDockHeightMaximum),
        [nameof(BooruGalleryMaximumPixels)] = new(BooruGalleryMaximumPixelsMinimum, BooruGalleryMaximumPixelsMaximum),
        [nameof(BooruGalleryMaximumWidth)] = new(BooruGalleryMaximumWidthMinimum, BooruGalleryMaximumWidthMaximum),
        [nameof(BooruGallerySampleMiB)] = new(BooruGallerySampleMiBMinimum, BooruGallerySampleMiBMaximum),
        [nameof(BooruGalleryTimeoutSeconds)] = new(BooruGalleryTimeoutSecondsMinimum, BooruGalleryTimeoutSecondsMaximum),
        [nameof(BooruHiddenTagTooltipLimit)] = new(BooruHiddenTagTooltipLimitMinimum, BooruHiddenTagTooltipLimitMaximum),
        [nameof(BooruLocalTagSuggestionCount)] = new(BooruLocalTagSuggestionMinimum, BooruLocalTagSuggestionMaximum),
        [nameof(BooruMediaSidebarDockHeight)] = new(BooruMediaSidebarDockHeightMinimum, BooruMediaSidebarDockHeightMaximum),
        [nameof(BooruOtherTabPreviewKiB)] = new(BooruOtherTabPreviewKiBMinimum, BooruOtherTabPreviewKiBMaximum),
        [nameof(BooruPinnedTagLimit)] = new(BooruPinnedTagLimitMinimum, BooruPinnedTagLimitMaximum),
        [nameof(BooruPreviewBackoffSeconds)] = new(BooruPreviewBackoffSecondsMinimum, BooruPreviewBackoffSecondsMaximum),
        [nameof(BooruPreviewCacheMiB)] = new(BooruPreviewCacheMiBMinimum, BooruPreviewCacheMiBMaximum),
        [nameof(BooruDetailTagColumnsMinimumWidth)] = new(BooruDetailTagColumnsMinimumWidthMinimum, BooruDetailTagColumnsMinimumWidthMaximum),
        [nameof(BooruPreviewRetries)] = new(BooruPreviewRetriesMinimum, BooruPreviewRetriesMaximum),
        [nameof(BooruResultTagsShown)] = new(BooruResultTagsShownMinimum, BooruResultTagsShownMaximum),
        [nameof(BooruRetryAfterCooldownHours)] = new(BooruRetryAfterCooldownMinimumHours, BooruRetryAfterCooldownMaximumHours),
        [nameof(BooruSavedResultsPerTab)] = new(BooruSavedResultsPerTabMinimum, BooruSavedResultsPerTabMaximum),
        [nameof(BooruSavedTabs)] = new(BooruSavedTabsMinimum, BooruSavedTabsMaximum),
        [nameof(BooruSearchHistoryLimit)] = new(BooruSearchHistoryLimitMinimum, BooruSearchHistoryLimitMaximum),
        [nameof(BooruSearchMemoryScopeLimit)] = new(BooruSearchMemoryScopeLimitMinimum, BooruSearchMemoryScopeLimitMaximum),
        [nameof(BooruSearchPages)] = new(BooruSearchPagesMinimum, BooruSearchPagesMaximum),
        [nameof(BooruSearchPostsPerPage)] = new(BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum),
        [nameof(BooruSearchTabs)] = new(BooruSearchTabsMinimum - 1, BooruSearchTabsMaximum - 1),
        [nameof(BooruTabMaxWidth)] = new(BooruTabWidthMinimum, BooruTabWidthMaximum),
        [nameof(BooruTabMinWidth)] = new(BooruTabWidthMinimum, BooruTabWidthMaximum),
        [nameof(BooruVideoAutoplayMaxMiB)] = new(BooruVideoAutoplayMaxMiBMinimum, BooruVideoAutoplayMaxMiBMaximum),
        [nameof(BooruWatcherIntervalMinutes)] = new(BooruWatcherIntervalMinutesMinimum, BooruWatcherIntervalMinutesMaximum),
        [nameof(BulkRetryConfirmTargets)] = new(BulkRetryConfirmTargetsMinimum, BulkRetryConfirmTargetsMaximum),
        [nameof(ClipboardPollIntervalSeconds)] = new(ClipboardPollIntervalSecondsMinimum, ClipboardPollIntervalSecondsMaximum),
        [nameof(ClipboardTextLimitKiB)] = new(ClipboardTextLimitKiBMinimum, ClipboardTextLimitKiBMaximum),
        [nameof(ClipboardUrlLimit)] = new(ClipboardUrlLimitMinimum, ClipboardUrlLimitMaximum),
        [nameof(CompletedMediaVerificationBacklog)] = new(CompletedMediaVerificationBacklogMinimum, CompletedMediaVerificationBacklogMaximum),
        [nameof(CompletedMediaVerificationHours)] = new(DownloadQueue.CompletedMediaVerificationMinHours, DownloadQueue.CompletedMediaVerificationMaxHours),
        [nameof(CompletedMediaVerificationReadMiBPerMinute)] = new(CompletedMediaVerificationReadMiBPerMinuteMinimum, CompletedMediaVerificationReadMiBPerMinuteMaximum),
        [nameof(CompletedMediaVerificationStartDelaySeconds)] = new(CompletedMediaVerificationStartDelaySecondsMinimum, CompletedMediaVerificationStartDelaySecondsMaximum),
        [nameof(CompletedMediaVerificationsPerMinute)] = new(DownloadQueue.CompletedMediaVerificationsMinPerMinute, DownloadQueue.CompletedMediaVerificationsMaxPerMinute),
        [nameof(CompletionScanTrayMilliseconds)] = new(Registry.CompletionScanTrayMillisecondsMinimum, Registry.CompletionScanTrayMillisecondsMaximum),
        [nameof(CompletionScanVisibleMilliseconds)] = new(Registry.CompletionScanVisibleMillisecondsMinimum, Registry.CompletionScanVisibleMillisecondsMaximum),
        [nameof(ContactSheetMaxTiles)] = new(ContactSheetMaxTilesMinimum, ContactSheetMaxTilesMaximum),
        [nameof(MediaControlsHideMs)] = new(MediaControlsHideMsMinimum, MediaControlsHideMsMaximum),
        [nameof(ControlsIdleHideMs)] = new(ControlsIdleHideMsMinimum, ControlsIdleHideMsMaximum),
        [nameof(DeletionMarkFileLimitMiB)] = new(DeletionMarkFileLimitMiBMinimum, DeletionMarkFileLimitMiBMaximum),
        [nameof(DeletionMarkLimit)] = new(DeletionMarkLimitMinimum, DeletionMarkLimitMaximum),
        [nameof(DirtyResourceBudget)] = new(DirtyResourceBudgetMinimum, DirtyResourceBudgetMaximum),
        [nameof(DownloadAttemptsPerFile)] = new(DownloadAttemptsPerFileMinimum, DownloadAttemptsPerFileMaximum),
        [nameof(DownloadFirstRetryMinutes)] = new(DownloadRetryMinutesMinimum, DownloadRetryMinutesMaximum),
        [nameof(DownloadLaterRetryMinutes)] = new(DownloadRetryMinutesMinimum, DownloadRetryMinutesMaximum),
        [nameof(DownloadNotFoundRetries)] = new(DownloadRetryPolicy.NotFoundRetriesMinimum, DownloadRetryPolicy.NotFoundRetriesMaximum),
        [nameof(DownloadTrimAfterJobs)] = new(DownloadTrimAfterJobsMinimum, DownloadTrimAfterJobsMaximum),
        [nameof(DownloadWaveTrimDelaySeconds)] = new(DownloadWaveTrimDelaySecondsMinimum, DownloadWaveTrimDelaySecondsMaximum),
        [nameof(DownloadWaveTrimThresholdMiB)] = new(DownloadWaveTrimThresholdMiBMinimum, DownloadWaveTrimThresholdMiBMaximum),
        [nameof(DownloadsDetailsDockHeight)] = new(DetailsDockRules.CompactHeight, DownloadsDetailsDockHeightMaximum, Fractional: true),
        [nameof(DownloadsDetailsListRows)] = new(DownloadsDetailsListRowsMinimum, DownloadsDetailsListRowsMaximum),
        [nameof(DownloadsInspectorDockWidth)] = new(DownloadsInspectorDockWidthMinimum, DownloadsInspectorDockWidthMaximum, Fractional: true, Nullable: true),
        [nameof(DroppedLinkFileMaxKiB)] = new(DroppedLinkFileMaxKiBMinimum, DroppedLinkFileMaxKiBMaximum),
        [nameof(ExportConfirmFiles)] = new(ExportConfirmFilesMinimum, ExportConfirmFilesMaximum),
        [nameof(ExportConfirmGiB)] = new(ExportConfirmGiBMinimum, ExportConfirmGiBMaximum),
        [nameof(ExportHistoryEntryLimit)] = new(ExportHistoryEntryLimitMinimum, ExportHistoryEntryLimitMaximum),
        [nameof(ExportHistorySizeMiB)] = new(ExportHistorySizeMiBMinimum, ExportHistorySizeMiBMaximum),
        [nameof(FavoriteEntryLimit)] = new(FavoriteEntryLimitMinimum, FavoriteEntryLimitMaximum),
        [nameof(FavoriteFileLimitMiB)] = new(FavoriteFileLimitMiBMinimum, FavoriteFileLimitMiBMaximum),
        [nameof(FilenameSearchPageSize)] = new(DialogPageLimitMinimum, DialogPageLimitMaximum),
        [nameof(FolderSourceCatalogLimitMiB)] = new(FolderSourceCatalogLimitMiBMinimum, FolderSourceCatalogLimitMiBMaximum),
        [nameof(FolderSourceGalleryHashWindow)] = new(FolderSourceGalleryHashWindowMinimum, FolderSourceGalleryHashWindowMaximum),
        [nameof(FolderSourceHashMaxFileGiB)] = new(FolderSourceHashMaxFileGiBMinimum, FolderSourceHashMaxFileGiBMaximum),
        [nameof(FolderSourceHashParallelism)] = new(FolderSourceHashParallelismMinimum, FolderSourceHashParallelismMaximum),
        [nameof(FolderSourceHashReadMiBPerMinute)] = new(FolderSourceHashReadMiBPerMinuteMinimum, FolderSourceHashReadMiBPerMinuteMaximum),
        [nameof(FolderSourceMaxFiles)] = new(FolderSourceMaxFilesMinimum, FolderSourceMaxFilesMaximum),
        [nameof(FolderSourceMaxRoots)] = new(FolderSourceMaxRootsMinimum, FolderSourceMaxRootsMaximum),
        [nameof(FolderSourceRescanMinutes)] = new(FolderSourceRescanMinutesMinimum, FolderSourceRescanMinutesMaximum),
        [nameof(FollowUpJitterSeconds)] = new(FollowUpJitterSecondsMinimum, FollowUpJitterSecondsMaximum),
        [nameof(ForeignThemeFileKiB)] = new(ForeignThemeFileKiBMinimum, ForeignThemeFileKiBMaximum),
        [nameof(FullscreenHeaderHideDelayMs)] = new(FullscreenHeaderHideDelayMsMinimum, FullscreenHeaderHideDelayMsMaximum),
        [nameof(GalleryAnimationFileMiB)] = new(GalleryAnimationFileMiBMinimum, GalleryAnimationFileMiBMaximum),
        [nameof(GalleryAnimationFrames)] = new(GalleryAnimationFramesMinimum, GalleryAnimationFramesMaximum),
        [nameof(GalleryAnimationMegapixels)] = new(GalleryAnimationMegapixelsMinimum, GalleryAnimationMegapixelsMaximum),
        [nameof(GalleryFilmstripHeight)] = new(GalleryFilmstripHeightMinimum, GalleryFilmstripHeightMaximum),
        [nameof(GalleryFilmstripPreload)] = new(GalleryFilmstripPreloadMinimum, GalleryFilmstripPreloadMaximum),
        [nameof(GalleryFilmstripTileGap)] = new(GalleryFilmstripTileGapMinimum, GalleryFilmstripTileGapMaximum),
        [nameof(GalleryFitMaxUpscalePercent)] = new(GalleryFitMaxUpscalePercentMinimum, GalleryFitMaxUpscalePercentMaximum),
        [nameof(GalleryImageCacheMiB)] = new(GalleryImageCacheMiBMinimum, GalleryImageCacheMiBMaximum),
        [nameof(GalleryImageFileMiB)] = new(GalleryImageFileMiBMinimum, GalleryImageFileMiBMaximum),
        [nameof(GalleryImageMegapixels)] = new(GalleryImageMegapixelsMinimum, GalleryImageMegapixelsMaximum),
        [nameof(GalleryMaxZoomPercent)] = new(GalleryMaxZoomPercentMinimum, GalleryMaxZoomPercentMaximum),
        [nameof(GalleryPostTagChipLimit)] = new(GalleryPostTagChipLimitMinimum, GalleryPostTagChipLimitMaximum),
        [nameof(GalleryPreloadAhead)] = new(GalleryPreloadAheadMinimum, GalleryPreloadAheadMaximum),
        [nameof(GalleryPreloadBehind)] = new(GalleryPreloadBehindMinimum, GalleryPreloadBehindMaximum),
        [nameof(GallerySlideshowSeconds)] = new(1, 300),
        [nameof(GallerySlideshowVideoRepeats)] = new(GallerySlideshowVideoRepeatsMinimum, GallerySlideshowVideoRepeatsMaximum),
        [nameof(GallerySlideshowVideoSeconds)] = new(GallerySlideshowVideoSecondsMinimum, GallerySlideshowVideoSecondsMaximum),
        [nameof(GalleryStatusDwellMs)] = new(GalleryStatusDwellMsMinimum, GalleryStatusDwellMsMaximum),
        [nameof(GalleryThreadDockHeight)] = new(GalleryThreadDockHeightMinimum, GalleryThreadDockHeightMaximum),
        [nameof(GalleryVideoSeekFarSeconds)] = new(GalleryVideoSeekFarSecondsMinimum, GalleryVideoSeekFarSecondsMaximum),
        [nameof(GalleryVideoSeekShortSeconds)] = new(GalleryVideoSeekShortSecondsMinimum, GalleryVideoSeekShortSecondsMaximum),
        [nameof(GalleryVideoSeekStepSeconds)] = new(GalleryVideoSeekStepSecondsMinimum, GalleryVideoSeekStepSecondsMaximum),
        [nameof(GalleryVideoVolumeWheelStep)] = new(GalleryVideoVolumeWheelStepMinimum, GalleryVideoVolumeWheelStepMaximum),
        [nameof(GtkCssImportLimitKiB)] = new(Desktop.Theming.GtkCssColorExtractor.MinimumKiB, Desktop.Theming.GtkCssColorExtractor.MaximumKiB),
        [nameof(HeaderTaglineIntervalMinutes)] = new(HeaderTaglineIntervalMinutesMinimum, HeaderTaglineIntervalMinutesMaximum),
        [nameof(HiddenPostLimit)] = new(HiddenPostLimitMinimum, HiddenPostLimitMaximum),
        [nameof(HostBackoffCapSeconds)] = new(Downloader.DownloadQueue.HostBackoffCapMinSeconds, Downloader.DownloadQueue.HostBackoffCapMaxSeconds),
        [nameof(HostBackoffQuietMinutes)] = new(Downloader.DownloadQueue.HostBackoffQuietMinMinutes, Downloader.DownloadQueue.HostBackoffQuietMaxMinutes),
        [nameof(HostBackoffStartSeconds)] = new(Downloader.DownloadQueue.HostBackoffStartMinSeconds, Downloader.DownloadQueue.HostBackoffStartMaxSeconds),
        [nameof(HostRecoverySeconds)] = new(HostRecoverySecondsMinimum, HostRecoverySecondsMaximum),
        [nameof(HttpBodyIdleDeadlineSeconds)] = new(HttpDeadlineMinimumSeconds, HttpBodyIdleDeadlineMaximumSeconds),
        [nameof(HttpHeaderDeadlineSeconds)] = new(HttpDeadlineMinimumSeconds, HttpHeaderDeadlineMaximumSeconds),
        [nameof(HttpOverallDeadlineSeconds)] = new(HttpDeadlineMinimumSeconds, HttpOverallDeadlineMaximumSeconds),
        [nameof(IconCacheBudgetMiB)] = new(ThemePackageLimits.IconCacheMinimum, ThemePackageLimits.IconCacheMaximum),
        [nameof(IconMaskMaxDimensionPx)] = new(ThemePackageLimits.IconMaskMinimum, ThemePackageLimits.IconMaskMaximum),
        [nameof(ImageTileDiskCacheMiB)] = new(ImageTileDiskCacheMiBMinimum, ImageTileDiskCacheMiBMaximum),
        [nameof(ImportCatalogLimitMiB)] = new(ImportCatalogLimitMiBMinimum, ImportCatalogLimitMiBMaximum),
        [nameof(ImportMaxBatchGiB)] = new(ImportMaxBatchGiBMinimum, ImportMaxBatchGiBMaximum),
        [nameof(ImportMaxBatches)] = new(ImportMaxBatchesMinimum, ImportMaxBatchesMaximum),
        [nameof(ImportMaxFileMiB)] = new(ImportMaxFileMiBMinimum, ImportMaxFileMiBMaximum),
        [nameof(ImportMaxFilesPerBatch)] = new(ImportMaxFilesPerBatchMinimum, ImportMaxFilesPerBatchMaximum),
        [nameof(ImportMaxTagsPerBatch)] = new(ImportMaxTagsPerBatchMinimum, ImportMaxTagsPerBatchMaximum),
        [nameof(ImportMaxTotalFiles)] = new(ImportMaxTotalFilesMinimum, ImportMaxTotalFilesMaximum),
        [nameof(InspectorExcerptLines)] = new(InspectorExcerptLinesMinimum, InspectorExcerptLinesMaximum),
        [nameof(MediaPanelAutoWidthPercent)] = new(MediaPanelAutoWidthPercentMinimum, MediaPanelAutoWidthPercentMaximum),
        [nameof(MediaDockAutoHeightPercent)] = new(MediaDockAutoHeightPercentMinimum, MediaDockAutoHeightPercentMaximum),
        [nameof(WideSidebarThreshold)] = new(WideSidebarThresholdMinimum, WideSidebarThresholdMaximum),
        [nameof(MediaDockColumnsFrom)] = new(MediaDockColumnsFromMinimum, MediaDockColumnsFromMaximum),
        [nameof(MediaDockKeepActionsBelow)] = new(MediaDockKeepActionsBelowMinimum, MediaDockKeepActionsBelowMaximum),
        [nameof(InspectorMediaInfoWidth)] = new(InspectorMediaInfoWidthMinimum, InspectorMediaInfoWidthMaximum),
        [nameof(InspectorCompactThumbnailBelow)] = new(InspectorCompactThumbnailBelowMinimum, InspectorCompactThumbnailBelowMaximum),
        [nameof(InspectorMediaHeightPercent)] = new(InspectorMediaHeightPercentMinimum, InspectorMediaHeightPercentMaximum),
        [nameof(InspectorMediaStrip)] = new(InspectorMediaStripMinimum, InspectorMediaStripMaximum),
        [nameof(InspectorPostLimit)] = new(InspectorPostLimitMinimum, InspectorPostLimitMaximum),
        [nameof(InspectorPosterCacheMiB)] = new(InspectorPosterCacheMiBMinimum, InspectorPosterCacheMiBMaximum),
        [nameof(InspectorQuoteLines)] = new(InspectorQuoteLinesMinimum, InspectorQuoteLinesMaximum),
        [nameof(InspectorReplyRefs)] = new(InspectorReplyRefsMinimum, InspectorReplyRefsMaximum),
        [nameof(InspectorSplitPostsPercent)] = new(InspectorSplitPostsPercentMinimum, InspectorSplitPostsPercentMaximum),
        [nameof(InspectorStageBottomPercent)] = new(InspectorStagePercentMinimum, InspectorStagePercentMaximum),
        [nameof(InspectorStageRightPercent)] = new(InspectorStagePercentMinimum, InspectorStagePercentMaximum),
        [nameof(InspectorPostsStageStackedPercent)] = new(InspectorStagePercentMinimum, InspectorStagePercentMaximum),
        [nameof(InspectorStageStackedPercent)] = new(InspectorStagePercentMinimum, InspectorStagePercentMaximum),
        [nameof(InspectorTileCount)] = new(InspectorTileCountMinimum, InspectorTileCountMaximum),
        [nameof(InspectorTileMaximumEdge)] = new(InspectorTileEdgeMinimum, InspectorTileEdgeMaximum),
        [nameof(InspectorTileMinimumEdge)] = new(InspectorTileEdgeMinimum, InspectorTileEdgeMaximum),
        [nameof(InspectorTileSize)] = new(InspectorTileSizeMinimum, InspectorTileSizeMaximum),
        [nameof(JournalStartupCacheMiB)] = new(WorkStateStore.JournalStartupCacheMinMiB, WorkStateStore.JournalStartupCacheMaxMiB),
        [nameof(LocalTaggerInputTensorMiB)] = new(LocalTaggerModelSettings.InputTensorMiBRange.Minimum, LocalTaggerModelSettings.InputTensorMiBRange.Maximum),
        [nameof(LocalTaggerManifestKiB)] = new(LocalTaggerModelSettings.ManifestKiBRange.Minimum, LocalTaggerModelSettings.ManifestKiBRange.Maximum),
        [nameof(LocalTaggerWeightsMiB)] = new(LocalTaggerModelSettings.WeightsMiBRange.Minimum, LocalTaggerModelSettings.WeightsMiBRange.Maximum),
        [nameof(MascotFileLimitKiB)] = new(MascotFileLimitKiBMinimum, MascotFileLimitKiBMaximum),
        [nameof(MascotSourceEdgePx)] = new(MascotSourceEdgePxMinimum, MascotSourceEdgePxMaximum),
        [nameof(MaxParallelDownloads)] = new(MaxParallelDownloadsMinimum, MaxParallelDownloadsMaximum),
        [nameof(MediaAccentCacheEntries)] = new(MediaAccentCacheEntriesMinimum, MediaAccentCacheEntriesMaximum),
        [nameof(MediaAccentTransitionMs)] = new(MediaAccentTransitionMsMinimum, MediaAccentTransitionMsMaximum),
        [nameof(MediaBadgeCollapseBelow)] = new(MediaBadgeCollapseBelowMinimum, MediaBadgeCollapseBelowMaximum),
        [nameof(MediaBadgeHideBelow)] = new(MediaBadgeHideBelowMinimum, MediaBadgeHideBelowMaximum),
        [nameof(MediaBadgeMaxPerCorner)] = new(MediaBadgeMaxPerCornerMinimum, MediaBadgeMaxPerCornerMaximum),
        [nameof(MediaConflictsPageSize)] = new(DialogPageLimitMinimum, DialogPageLimitMaximum),
        [nameof(MediaHashSearchPageSize)] = new(DialogPageLimitMinimum, DialogPageLimitMaximum),
        [nameof(MediaIndexCacheLimitMiB)] = new(MediaIndexCacheMinimumLimitMiB, MediaIndexCacheMaximumLimitMiB),
        [nameof(MediaIndexMaxEntries)] = new(MediaIndexMaxEntriesMinimum, MediaIndexMaxEntriesMaximum),
        [nameof(MediaIndexMaxThreads)] = new(MediaIndexMaxThreadsMinimum, MediaIndexMaxThreadsMaximum),
        [nameof(MediaPanelDockHeight)] = new(MediaPanelDockHeightMinimum, MediaPanelDockHeightMaximum),
        [nameof(MediaPanelMinimumPageWidth)] = new(MediaPanelMinimumPageWidthMinimum, MediaPanelMinimumPageWidthMaximum),
        [nameof(MediaPanelThumbnailWaitMs)] = new(MediaPanelThumbnailWaitMsMinimum, MediaPanelThumbnailWaitMsMaximum),
        [nameof(MediaSidebarInfoMaximumShare)] = new(MediaSidebarInfoMaximumShareMinimum, MediaSidebarInfoMaximumShareMaximum),
        [nameof(MediaTagListTop)] = new(MediaTagListTopMinimum, MediaTagListTopMaximum),
        [nameof(MediaTrashDays)] = new(MediaTrashPolicy.MinDays, MediaTrashPolicy.MaxDays),
        [nameof(MediaTrashGiB)] = new(MediaTrashPolicy.MinGiB, MediaTrashPolicy.MaxGiB),
        [nameof(MediaTrashWarning)] = new(MediaTrashPolicy.MinWarning, MediaTrashPolicy.MaxWarning),
        [nameof(MediaUnavailableDelayMs)] = new(MediaUnavailableDelayMsMinimum, MediaUnavailableDelayMsMaximum),
        [nameof(MediaVerificationHistoryLimit)] = new(Storage.VerifiedManifestStamp.HistoryMinimum, Storage.VerifiedManifestStamp.HistoryMaximum),
        [nameof(MinimumFreeSpaceGiB)] = new(MinimumFreeSpaceGiBMinimum, MinimumFreeSpaceGiBMaximum),
        [nameof(MotionDurationPercent)] = new(MotionDurationPercentMinimum, MotionDurationPercentMaximum),
        [nameof(OverlayDepth)] = new(OverlayDepthMinimum, OverlayDepthMaximum),
        [nameof(PageHeaderTitleMinWidth)] = new(PageHeaderTitleMinWidthMinimum, PageHeaderTitleMinWidthMaximum),
        [nameof(ParallelDownloadsPerSource)] = new(1, Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit),
        [nameof(ParallelDownloadsSafetyLimit)] = new(1, Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit),
        [nameof(PerfBackgroundIntervalSeconds)] = new(PerfBackgroundIntervalSecondsMinimum, PerfBackgroundIntervalSecondsMaximum),
        [nameof(PerfExportMinutes)] = new(PerfExportMinutesMinimum, PerfExportMinutesMaximum),
        [nameof(PerfGraphMinutes)] = new(PerfGraphMinutesMinimum, PerfGraphMinutesMaximum),
        [nameof(PerfHistoryMiB)] = new(PerfHistoryMiBMinimum, PerfHistoryMiBMaximum),
        [nameof(PerfHistorySamples)] = new(PerfHistorySamplesMinimum, PerfHistorySamplesMaximum),
        [nameof(PerfSampleIntervalMs)] = new(PerfSampleIntervalMsMinimum, PerfSampleIntervalMsMaximum),
        [nameof(PerfUnattributedReadMinutes)] = new(PerfUnattributedReadMinutesMinimum, PerfUnattributedReadMinutesMaximum),
        [nameof(PerfUnattributedReadThresholdMiB)] = new(PerfUnattributedReadThresholdMiBMinimum, PerfUnattributedReadThresholdMiBMaximum),
        [nameof(PhotoHashBatchSize)] = new(PhotoHashBatchMin, PhotoHashBatchMax),
        [nameof(PhotoHashCacheMiB)] = new(8, 512),
        [nameof(PhotoHashCandidateBatchSize)] = new(PhotoHashCandidateBatchSizeMinimum, PhotoHashCandidateBatchSizeMaximum),
        [nameof(PhotoHashCpuPercent)] = new(5, 100),
        [nameof(PhotoHashDecodeMiB)] = new(8, 128),
        [nameof(PhotoHashDistance)] = new(0, 64),
        [nameof(PhotoHashFailureEntries)] = new(PhotoHashFailuresMin, PhotoHashFailuresMax),
        [nameof(PhotoHashFileMiB)] = new(1, 64),
        [nameof(PhotoHashManifestCacheMiB)] = new(PhotoHashManifestCacheMiBMinimum, PhotoHashManifestCacheMiBMaximum),
        [nameof(PhotoHashManifestCacheViews)] = new(PhotoHashManifestCacheViewsMinimum, PhotoHashManifestCacheViewsMaximum),
        [nameof(PhotoHashMaxResults)] = new(1, 500),
        [nameof(PhotoHashMegapixels)] = new(1, 40),
        [nameof(PhotoHashMemoEntries)] = new(PhotoHashMemoEntriesMinimum, PhotoHashMemoEntriesMaximum),
        [nameof(PhotoHashParallelism)] = new(1, 2),
        [nameof(PhotoHashPassIntervalSeconds)] = new(PhotoHashPassIntervalSecondsMinimum, PhotoHashPassIntervalSecondsMaximum),
        [nameof(PhotoHashPosterBufferMiB)] = new(PhotoHashPosterBufferMiBMinimum, PhotoHashPosterBufferMiBMaximum),
        [nameof(PhotoHashPosterMemoEntries)] = new(PhotoHashPosterMemoEntriesMinimum, PhotoHashPosterMemoEntriesMaximum),
        [nameof(PhotoHashPreviewParallelism)] = new(PhotoHashPreviewParallelismMinimum, PhotoHashPreviewParallelismMaximum),
        [nameof(PhotoHashStartupSeconds)] = new(PhotoHashStartupMin, PhotoHashStartupMax),
        [nameof(PhotoHashWarmCacheMiB)] = new(PhotoHashWarmCacheMiBMinimum, PhotoHashWarmCacheMiBMaximum),
        [nameof(PixelBufferReleaseSeconds)] = new(PixelBufferReleaseSecondsMinimum, PixelBufferReleaseSecondsMaximum),
        [nameof(PluginConsecutiveFailedStartLimit)] = new(PluginHost.Contracts.PluginWorkerOptions.ConsecutiveFailedStartsMinimum, PluginHost.Contracts.PluginWorkerOptions.ConsecutiveFailedStartsMaximum),
        [nameof(PluginExitDrainGraceSeconds)] = new(PluginHost.Contracts.PluginWorkerOptions.ExitDrainGraceSecondsMinimum, PluginHost.Contracts.PluginWorkerOptions.ExitDrainGraceSecondsMaximum),
        [nameof(PluginFilterHeapMiB)] = new(256, 2048),
        [nameof(PluginMaximumProductionWorkers)] = new(1, 8),
        [nameof(PluginSharedCrashIsolationThreshold)] = new(PluginHost.Contracts.PluginWorkerOptions.SharedCrashIsolationThresholdMinimum, PluginHost.Contracts.PluginWorkerOptions.SharedCrashIsolationThresholdMaximum),
        [nameof(PluginSourceHeapMiB)] = new(128, 1024),
        [nameof(PluginSourcesPerWorker)] = new(PluginSourcesPerWorkerMinimum, PluginSourcesPerWorkerMaximum),
        [nameof(PluginWorkerGen0BudgetMiB)] = new(PluginWorkerGen0BudgetMiBMinimum, PluginWorkerGen0BudgetMiBMaximum),
        [nameof(PluginWorkerIdleMinutes)] = new(1, 30),
        [nameof(PostBookmarkLimit)] = new(PostBookmarkLimitMinimum, PostBookmarkLimitMaximum),
        [nameof(PostFilterRuleLimit)] = new(PostFilterRuleLimitMinimum, PostFilterRuleLimitMaximum),
        [nameof(PosterCacheFileLimit)] = new(PosterCacheFileLimitMinimum, PosterCacheFileLimitMaximum),
        [nameof(PosterCacheLimitMiB)] = new(PosterCacheLimitMiBMinimum, PosterCacheLimitMiBMaximum),
        [nameof(PosterPreviewInputMiB)] = new(PosterPreviewInputMiBMinimum, PosterPreviewInputMiBMaximum),
        [nameof(PrivateTagCustomKindLimit)] = new(PrivateTagCustomKindMinimum, PrivateTagCustomKindMaximum),
        [nameof(PrivateTagFileLimitMiB)] = new(PrivateTagFileMinimumLimitMiB, PrivateTagFileMaximumLimitMiB),
        [nameof(PrivateTagLimit)] = new(PrivateTagMinimumLimit, PrivateTagMaximumLimit),
        [nameof(PrivateTagParentLimit)] = new(PrivateTagParentMinimum, PrivateTagParentMaximum),
        [nameof(ProfileActivationTimeoutMilliseconds)] = new(ProfileActivationTimeoutMillisecondsMinimum, ProfileActivationTimeoutMillisecondsMaximum),
        [nameof(CustomSchemeCount)] = new(CustomSchemeCountMinimum, CustomSchemeCountMaximum),
        [nameof(CustomSchemeLength)] = new(CustomSchemeLengthMinimum, CustomSchemeLengthMaximum),
        [nameof(ProfileUrlCount)] = new(ProfileUrlCountMinimum, ProfileUrlCountMaximum),
        [nameof(ProfileUrlLengthKiB)] = new(ProfileUrlLengthKiBMinimum, ProfileUrlLengthKiBMaximum),
        [nameof(ProfileUrlTimeoutMilliseconds)] = new(ProfileUrlTimeoutMillisecondsMinimum, ProfileUrlTimeoutMillisecondsMaximum),
        [nameof(ProfileRegistryLimit)] = new(ProfileRegistryLimitMinimum, ProfileRegistryLimitMaximum),
        [nameof(QuickTagFilenameTokens)] = new(QuickTagFilenameTokensMinimum, QuickTagFilenameTokensMaximum),
        [nameof(QuickTagMarkedMediaLimit)] = new(QuickTagMarkedMediaLimitMinimum, QuickTagMarkedMediaLimitMaximum),
        [nameof(QuickTagNeighbourScan)] = new(QuickTagNeighbourScanMinimum, QuickTagNeighbourScanMaximum),
        [nameof(QuickTagPanelSuggestionLimit)] = new(QuickTagPanelSuggestionLimitMinimum, QuickTagPanelSuggestionLimitMaximum),
        [nameof(QuickTagRecentCount)] = new(QuickTagRecentCountMinimum, QuickTagRecentCountMaximum),
        [nameof(QuickTagSourceTagsPerMedium)] = new(QuickTagSourceTagsPerMediumMinimum, QuickTagSourceTagsPerMediumMaximum),
        [nameof(QuickTagSuggestionCount)] = new(QuickTagSuggestionCountMinimum, QuickTagSuggestionCountMaximum),
        [nameof(QuickTagUndoDepth)] = new(QuickTagUndoDepthMinimum, QuickTagUndoDepthMaximum),
        [nameof(ReaderContentMinimumWidth)] = new(ReaderDisplayPreferences.ContentWidthMinimum, ReaderDisplayPreferences.ContentWidthMaximum),
        [nameof(ReaderFindHistoryLimit)] = new(ReaderFindHistoryLimitMinimum, ReaderFindHistoryLimitMaximum),
        [nameof(ReaderFindMaxHits)] = new(ReaderFindMaxHitsMinimum, ReaderFindMaxHitsMaximum),
        [nameof(ReaderFindMaxPosts)] = new(ReaderFindMaxPostsMinimum, ReaderFindMaxPostsMaximum),
        [nameof(ReaderFindMaxTextMiB)] = new(ReaderFindMaxTextMiBMinimum, ReaderFindMaxTextMiBMaximum),
        [nameof(ReaderFocusedMediaScalePercent)] = new(ReaderFocusedMediaScalePercentMinimum, ReaderFocusedMediaScalePercentMaximum),
        [nameof(ReaderFocusedPostTopPaddingPercent)] = new(ReaderFocusedPostTopPaddingPercentMinimum, ReaderFocusedPostTopPaddingPercentMaximum),
        [nameof(ReaderFoldLines)] = new(ReaderFoldLinesMinimum, ReaderFoldLinesMaximum),
        [nameof(ReaderGroupLimit)] = new(ReaderGroupLimitMinimum, ReaderGroupLimitMaximum),
        [nameof(ReaderHoverEnlargeDelayMs)] = new(ReaderHoverEnlargeDelayMsMinimum, ReaderHoverEnlargeDelayMsMaximum),
        [nameof(ReaderHoverEnlargeSize)] = new(ReaderHoverEnlargeSizeMinimum, ReaderHoverEnlargeSizeMaximum),
        [nameof(ReaderHoverVideoDelayMs)] = new(ReaderHoverVideoDelayMsMinimum, ReaderHoverVideoDelayMsMaximum),
        [nameof(ReaderHoverVideoInterval)] = new(ReaderHoverVideoIntervalMinimum, ReaderHoverVideoIntervalMaximum),
        [nameof(ReaderHoverVideoMaxFileMiB)] = new(ReaderHoverVideoMaxFileMiBMinimum, ReaderHoverVideoMaxFileMiBMaximum),
        [nameof(ReaderHoverVideoMaxMegapixels)] = new(ReaderHoverVideoMaxMegapixelsMinimum, ReaderHoverVideoMaxMegapixelsMaximum),
        [nameof(ReaderInlineVideoMaxFileMiB)] = new(ReaderInlineVideoMaxFileMiBMinimum, ReaderInlineVideoMaxFileMiBMaximum),
        [nameof(ReaderInlineVideoMaxPlayers)] = new(ReaderInlineVideoMaxPlayersMinimum, ReaderInlineVideoMaxPlayersMaximum),
        [nameof(ReaderMediaGridTextLimit)] = new(ReaderMediaGridTextLimitMinimum, ReaderMediaGridTextLimitMaximum),
        [nameof(ReaderMediaSidebarDockHeight)] = new(ReaderMediaSidebarDockHeightMinimum, ReaderMediaSidebarDockHeightMaximum),
        [nameof(ReaderMediaSidebarMinimumWidth)] = new(ReaderMediaSidebarMinimumWidthMinimum, ReaderMediaSidebarMinimumWidthMaximum),
        [nameof(ReaderMediaSidebarWidth)] = new(ReaderMediaSidebarWidthMinimum, ReaderMediaSidebarWidthMaximum),
        [nameof(ReaderMediaStripLimit)] = new(ReaderMediaStripLimitMinimum, ReaderMediaStripLimitMaximum),
        [nameof(ReaderPreviewDelayMs)] = new(ReaderPreviewDelayMsMinimum, ReaderPreviewDelayMsMaximum),
        [nameof(ReaderPreviewLines)] = new(ReaderPreviewLinesMinimum, ReaderPreviewLinesMaximum),
        [nameof(ReaderPreviewPrefetchPosts)] = new(ReaderPreviewPrefetchPostsMinimum, ReaderPreviewPrefetchPostsMaximum),
        [nameof(ReaderPreviewSizeMemory)] = new(ReaderPreviewSizeMemoryMinimum, ReaderPreviewSizeMemoryMaximum),
        [nameof(ReaderProjectionMiB)] = new(ReaderProjectionMiBMinimum, ReaderProjectionMiBMaximum),
        [nameof(ReaderReplyLines)] = new(ReaderReplyLinesMinimum, ReaderReplyLinesMaximum),
        [nameof(ReaderAutomaticReplyLimit)] = new(ReaderAutomaticReplyLimitMinimum, ReaderAutomaticReplyLimitMaximum),
        [nameof(ReaderReplyStep)] = new(ReaderReplyStepMinimum, ReaderReplyStepMaximum),
        [nameof(ReaderTagQuickSuggestionLimit)] = new(ReaderTagQuickSuggestionLimitMinimum, ReaderTagQuickSuggestionLimitMaximum),
        [nameof(ReaderTextlessMediaWidth)] = new(ReaderTextlessMediaWidthMinimum, ReaderTextlessMediaWidthMaximum),
        [nameof(ReaderThreadingDepth)] = new(ReaderThreadingDepthMinimum, ReaderThreadingDepthMaximum),
        [nameof(ReaderThumbnailWidth)] = new(ReaderThumbnailWidthMinimum, ReaderThumbnailWidthMaximum),
        [nameof(ReaderOpeningMediaWidth)] = new(ReaderOpeningMediaWidthMinimum, ReaderOpeningMediaWidthMaximum),
        [nameof(ReadingHistoryLimit)] = new(ReadingHistoryLimitMinimum, ReadingHistoryLimitMaximum),
        [nameof(ReadingHistoryMenuEntries)] = new(ReadingHistoryMenuEntriesMinimum, ReadingHistoryMenuEntriesMaximum),
        [nameof(RecheckTimer)] = new(AdaptiveRecheckSettings.MinimumSeconds, (uint.MaxValue - 1) / 1000),
        [nameof(RestoreStartWindowSeconds)] = new(RestoreStartWindowSecondsMinimum, RestoreStartWindowSecondsMaximum),
        [nameof(SavedMediaFilterLimit)] = new(SavedMediaFilterMinimum, SavedMediaFilterMaximum),
        [nameof(SavedSearchLimit)] = new(SavedSearchLimitMinimum, SavedSearchLimitMaximum),
        [nameof(SessionVerifiedMediaHours)] = new(SessionVerifiedMediaHoursMinimum, SessionVerifiedMediaHoursMaximum),
        [nameof(ShutdownTimeLimitSeconds)] = new(ShutdownTimeLimitSecondsMinimum, ShutdownTimeLimitSecondsMaximum),
        [nameof(SidebarPreviewMaximumPixels)] = new(SidebarPreviewMaximumPixelsMinimum, SidebarPreviewMaximumPixelsMaximum),
        [nameof(SkiaFontCacheMiB)] = new(SkiaFontCacheMiBMinimum, SkiaFontCacheMiBMaximum),
        [nameof(SkiaResourceCacheMiB)] = new(SkiaResourceCacheMiBMinimum, SkiaResourceCacheMiBMaximum),
        [nameof(SlashTagSuggestionCount)] = new(SlashTagSuggestionCountMinimum, SlashTagSuggestionCountMaximum),
        [nameof(SourcesWatchPreviewRows)] = new(SourcesWatchPreviewRowsMinimum, SourcesWatchPreviewRowsMaximum),
        [nameof(SqliteArchiveCacheMiB)] = new(SqliteArchiveCacheMiBMinimum, SqliteArchiveCacheMiBMaximum),
        [nameof(SqliteMmapMiB)] = new(SqliteMmapMiBMinimum, SqliteMmapMiBMaximum),
        [nameof(SqliteWalCheckpointMiB)] = new(SqliteWalCheckpointMiBMinimum, SqliteWalCheckpointMiBMaximum),
        [nameof(SqliteWorkCacheMiB)] = new(SqliteWorkCacheMiBMinimum, SqliteWorkCacheMiBMaximum),
        [nameof(StatsBackgroundIntervalMs)] = new(StatsBackgroundIntervalMsMinimum, StatsBackgroundIntervalMsMaximum),
        [nameof(StatsErrorHistoryEntries)] = new(StatsErrorHistoryEntriesMinimum, StatsErrorHistoryEntriesMaximum),
        [nameof(StatsHistorySamples)] = new(StatsHistorySamplesMinimum, StatsHistorySamplesMaximum),
        [nameof(StatsMaxSources)] = new(StatsMaxSourcesMinimum, StatsMaxSourcesMaximum),
        [nameof(StatsPersistIntervalMinutes)] = new(StatsPersistIntervalMinutesMinimum, StatsPersistIntervalMinutesMaximum),
        [nameof(StatsRetentionDays)] = new(StatsRetentionDaysMinimum, StatsRetentionDaysMaximum),
        [nameof(StatsSampleIntervalMs)] = new(StatsSampleIntervalMsMinimum, StatsSampleIntervalMsMaximum),
        [nameof(SystemFontConfigKiB)] = new(SystemFontCatalog.ConfigKiBMinimum, SystemFontCatalog.ConfigKiBMaximum),
        [nameof(SystemFontFamilyLimit)] = new(SystemFontCatalog.FamilyLimitMinimum, SystemFontCatalog.FamilyLimitMaximum),
        [nameof(SystemNotificationsMinIntervalMinutes)] = new(SystemNotificationsMinIntervalMinutesMinimum, SystemNotificationsMinIntervalMinutesMaximum),
        [nameof(TagQueueConfirmAbove)] = new(TagQueueConfirmAboveMinimum, TagQueueConfirmAboveMaximum),
        [nameof(TagQueueFileLimitMiB)] = new(TagQueueFileLimitMiBMinimum, TagQueueFileLimitMiBMaximum),
        [nameof(TagQueueGroupLimit)] = new(TagQueueGroupLimitMinimum, TagQueueGroupLimitMaximum),
        [nameof(TagQueueGroupNameLimit)] = new(TagQueueGroupNameLimitMinimum, TagQueueGroupNameLimitMaximum),
        [nameof(TagQueueHistory)] = new(TagQueueHistoryMinimum, TagQueueHistoryMaximum),
        [nameof(TagQueueLimit)] = new(TagQueueLimitMinimum, TagQueueLimitMaximum),
        [nameof(TagQueueUndoDepth)] = new(TagQueueUndoDepthMinimum, TagQueueUndoDepthMaximum),
        [nameof(TagQueueWalkWindow)] = new(TagQueueWalkWindowMinimum, TagQueueWalkWindowMaximum),
        [nameof(TagStampSize)] = new(TagStampSizeMinimum, TagStampSizeMaximum),
        [nameof(TagSuggestionConfidencePercent)] = new(TagSuggestionSettings.ConfidenceThresholdRange.Minimum, TagSuggestionSettings.ConfidenceThresholdRange.Maximum),
        [nameof(TagSuggestionStoreMiB)] = new(TagSuggestionSettings.StoreLimitMiBRange.Minimum, TagSuggestionSettings.StoreLimitMiBRange.Maximum),
        [nameof(TaggingCardCount)] = new(TaggingCardCountMinimum, TaggingCardCountMaximum),
        [nameof(TaggingPanelDockHeight)] = new(TaggingPanelDockHeightMinimum, TaggingPanelDockHeightMaximum),
        [nameof(TaggingPanelStageWidth)] = new(TaggingPanelStageWidthMinimum, TaggingPanelStageWidthMaximum, ZeroIsAutomatic: true),
        [nameof(TargetGateMaximumTargets)] = new(TargetGateMaximumTargetsMinimum, TargetGateMaximumTargetsMaximum),
        [nameof(TargetGateRecheckSeconds)] = new(TargetGateRecheckSecondsMinimum, TargetGateRecheckSecondsMaximum),
        [nameof(ThemeFontFileKiB)] = new(ThemePackageLimits.FontFileMinimum, ThemePackageLimits.FontFileMaximum),
        [nameof(ThemeFontFiles)] = new(ThemePackageLimits.FontFilesMinimum, ThemePackageLimits.FontFilesMaximum),
        [nameof(ThemeFontsMiB)] = new(ThemePackageLimits.FontsMinimum, ThemePackageLimits.FontsMaximum),
        [nameof(ThemeManifestKiB)] = new(DesignTokenBounds.ThemeFileLimitKiBMinimum, DesignTokenBounds.ThemeFileLimitKiBMaximum),
        [nameof(ThemePackMiB)] = new(ThemePackageLimits.PackMinimum, ThemePackageLimits.PackMaximum),
        [nameof(LanguagePackEntries)] = new(LanguagePackEntriesMinimum, LanguagePackEntriesMaximum),
        [nameof(ThemeTokenEntries)] = new(DesignTokenBounds.ThemeTokenMaxEntriesMinimum, DesignTokenBounds.ThemeTokenMaxEntriesMaximum),
        [nameof(ThumbnailCacheMiB)] = new(ThumbnailCacheMiBMinimum, ThumbnailCacheMiBMaximum),
        [nameof(ThumbnailCacheTiles)] = new(ThumbnailCacheTilesMinimum, ThumbnailCacheTilesMaximum),
        [nameof(TileHoverDelayMilliseconds)] = new(TileHoverDelayMillisecondsMinimum, TileHoverDelayMillisecondsMaximum),
        [nameof(TileHoverMaximumEdgePixels)] = new(TileHoverMaximumEdgePixelsMinimum, TileHoverMaximumEdgePixelsMaximum),
        [nameof(GridArrowDebounceMilliseconds)] = new(GridArrowDebounceMillisecondsMinimum, GridArrowDebounceMillisecondsMaximum),
        [nameof(ToastActionSeconds)] = new(ToastActionSecondsMinimum, ToastActionSecondsMaximum),
        [nameof(ToastMaximumSeconds)] = new(ToastMaximumSecondsMinimum, ToastMaximumSecondsMaximum),
        [nameof(ToastMaximumWidth)] = new(ToastMaximumWidthMinimum, ToastMaximumWidthMaximum),
        [nameof(ToastMinimumSeconds)] = new(ToastMinimumSecondsMinimum, ToastMinimumSecondsMaximum),
        [nameof(ToastMinimumWidth)] = new(ToastMinimumWidthMinimum, ToastMinimumWidthMaximum),
        [nameof(ToastPopupMiB)] = new(ToastPopupMiBMinimum, ToastPopupMiBMaximum),
        [nameof(ToastVisibleCount)] = new(ToastVisibleCountMinimum, ToastVisibleCountMaximum),
        [nameof(ToastWarningSeconds)] = new(ToastWarningSecondsMinimum, ToastWarningSecondsMaximum),
        [nameof(TrayHostProbeMinutes)] = new(TrayHostProbeMinutesMinimum, TrayHostProbeMinutesMaximum),
        [nameof(UiTextPercent)] = new(UiTextPercentMinimum, UiTextPercentMaximum),
        [nameof(SettingsContentMaxWidth)] = new(SettingsContentMaxWidthMinimum, SettingsContentMaxWidthMaximum),
        [nameof(UpdateIntervalHours)] = new(UpdateIntervalMinimumHours, UpdateIntervalMaximumHours),
        [nameof(UpdateRetryMinutes)] = new(UpdateRetryMinimumMinutes, UpdateRetryMaximumMinutes),
        [nameof(UrlTextExportLimitMiB)] = new(UrlTextExportLimitMiBMinimum, UrlTextExportLimitMiBMaximum),
        [nameof(VideoPreviewFileMiB)] = new(VideoPreviewFileMiBMinimum, VideoPreviewFileMiBMaximum),
        [nameof(VideoScrubCacheLimitMiB)] = new(VideoScrubCacheLimitMiBMinimum, VideoScrubCacheLimitMiBMaximum),
        [nameof(VideoVolume)] = new(0, 100),
        [nameof(ViewerBackdropCacheEntries)] = new(ViewerBackdropCacheEntriesMinimum, ViewerBackdropCacheEntriesMaximum),
        [nameof(ViewerBackdropIntensityPercent)] = new(ViewerBackdropIntensityPercentMinimum, ViewerBackdropIntensityPercentMaximum),
        [nameof(WarmstartCacheLimitMiB)] = new(WarmstartCacheLimitMiBMinimum, WarmstartCacheLimitMiBMaximum),
        [nameof(WarmstartMemoryLimitMiB)] = new(WarmstartMemoryLimitMiBMinimum, WarmstartMemoryLimitMiBMaximum),
        [nameof(WarmstartSectionLimitKiB)] = new(WarmstartSectionLimitKiBMinimum, WarmstartSectionLimitKiBMaximum),
        [nameof(WindowHeight)] = new(240, 10000, Fractional: true),
        [nameof(WindowMaterialOpacity)] = new(WindowMaterialPreferences.OpacityMinimum, WindowMaterialPreferences.OpacityMaximum),
        [nameof(WindowMaterialRestoreDelayMs)] = new(WindowMaterialPreferences.RestoreDelayMinimum, WindowMaterialPreferences.RestoreDelayMaximum),
        [nameof(WindowWidth)] = new(320, 10000, Fractional: true),
        [nameof(WorkViewSwitchNoticeSeconds)] = new(WorkViewSwitchNoticeSecondsMinimum, WorkViewSwitchNoticeSecondsMaximum),
        [nameof(WorkspacePageSaveDelayMs)] = new(WorkspacePageSaveDelayMsMinimum, WorkspacePageSaveDelayMsMaximum),
        [nameof(WorkspacePageSaveMaxAgeMs)] = new(WorkspacePageSaveMaxAgeMsMinimum, WorkspacePageSaveMaxAgeMsMaximum),
        [nameof(WriterManifestCacheMiB)] = new(Storage.MediaStore.WriterManifestCacheMinMiB, Storage.MediaStore.WriterManifestCacheMaxMiB),
        [nameof(YtDlpSocketTimeoutSeconds)] = new(YtDlpSocketTimeoutSecondsMinimum, YtDlpSocketTimeoutSecondsMaximum),
    };

    private static bool TryGetNumericRange(string name, out NumericRange range)
    {
        if (NumericRanges.TryGetValue(name, out range)) return true;
        if (!name.StartsWith("BooruDetail", StringComparison.Ordinal)) return false;
        foreach (BooruDetailLimit limit in BooruDetailLimits)
        {
            if (limit.Name != name) continue;
            range = new(limit.Minimum, limit.Maximum);
            return true;
        }
        return false;
    }

    private static readonly Dictionary<string, NumericRange> PersonalNumericRanges = new(StringComparer.Ordinal)
    {
        [nameof(MeowChan.Desktop.Theming.PersonalAppearance.ShapePercent)] = new(MeowChan.Desktop.Theming.PersonalAppearance.ShapePercentMinimum, MeowChan.Desktop.Theming.PersonalAppearance.ShapePercentMaximum, Nullable: true),
        [nameof(MeowChan.Desktop.Theming.PersonalAppearance.DensityPercent)] = new(MeowChan.Desktop.Theming.PersonalAppearance.DensityPercentMinimum, MeowChan.Desktop.Theming.PersonalAppearance.DensityPercentMaximum, Nullable: true),
        [nameof(MeowChan.Desktop.Theming.PersonalAppearance.ReaderFontDip)] = new(MeowChan.Desktop.Theming.PersonalAppearance.ReaderFontDipMinimum, MeowChan.Desktop.Theming.PersonalAppearance.ReaderFontDipMaximum, Nullable: true),
        [nameof(MeowChan.Desktop.Theming.PersonalAppearance.ReaderLineHeightPercent)] = new(MeowChan.Desktop.Theming.PersonalAppearance.ReaderLineHeightPercentMinimum, MeowChan.Desktop.Theming.PersonalAppearance.ReaderLineHeightPercentMaximum, Nullable: true),
    };

    private static readonly Dictionary<string, NumericRange> DownloadsPostsNumericRanges = new(StringComparer.Ordinal)
    {
        [nameof(DownloadsPostsLayoutSettings.ShortPostMaxChars)] = new(DownloadsPostsLayoutSettings.ShortPostMaxCharsMinimum, DownloadsPostsLayoutSettings.ShortPostMaxCharsMaximum),
        [nameof(DownloadsPostsLayoutSettings.ShortPostMaxLines)] = new(DownloadsPostsLayoutSettings.ShortPostMaxLinesMinimum, DownloadsPostsLayoutSettings.ShortPostMaxLinesMaximum),
        [nameof(DownloadsPostsLayoutSettings.SidePostTextMinWidth)] = new(DownloadsPostsLayoutSettings.SidePostTextMinWidthMinimum, DownloadsPostsLayoutSettings.SidePostTextMinWidthMaximum),
        [nameof(DownloadsPostsLayoutSettings.SideReplyMinWidth)] = new(DownloadsPostsLayoutSettings.SideReplyMinWidthMinimum, DownloadsPostsLayoutSettings.SideReplyMinWidthMaximum),
        [nameof(DownloadsPostsLayoutSettings.SideReplyMaxWidth)] = new(DownloadsPostsLayoutSettings.SideReplyMaxWidthMinimum, DownloadsPostsLayoutSettings.SideReplyMaxWidthMaximum),
        [nameof(DownloadsPostsLayoutSettings.ReplyPreviewMaxLines)] = new(DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMinimum, DownloadsPostsLayoutSettings.ReplyPreviewMaxLinesMaximum),
        [nameof(DownloadsPostsLayoutSettings.InitialVisibleReplies)] = new(DownloadsPostsLayoutSettings.InitialVisibleRepliesMinimum, DownloadsPostsLayoutSettings.InitialVisibleRepliesMaximum),
        [nameof(DownloadsPostsLayoutSettings.FilterActionLabelsWidth)] = new(DownloadsPostsLayoutSettings.FilterActionLabelsWidthMinimum, DownloadsPostsLayoutSettings.FilterActionLabelsWidthMaximum),
        [nameof(DownloadsPostsLayoutSettings.FilterSearchMinWidth)] = new(DownloadsPostsLayoutSettings.FilterSearchMinWidthMinimum, DownloadsPostsLayoutSettings.FilterSearchMinWidthMaximum),
    };

    private sealed record SettingsNumericRepair(string Original, string Corrected, string[] Values, bool IsCorrupt);

    private SettingsNumericRepair? _numericRepair;
    private (string Backup, string[] Values)? _numericRepairNotice;

    internal string? TakeNumericRepairNotice()
    {
        if (_numericRepairNotice is not { } notice) return null;
        _numericRepairNotice = null;
        return Texts.T("settings.load.numericRepair", notice.Backup) + "\n\n" + string.Join("\n", notice.Values);
    }

    internal void PersistNumericRepair(ProfileLease lease, ProfileAdmissionToken admission)
    {
        if (_numericRepair is not { } repair) return;
        string path = Path.Combine(lease.ProfileDirectory, SettingsFileName);
        string? backup = lease.RunStoreWrite(admission, () =>
        {
            if (ReadSettingsText(path) != repair.Original)
                throw new IOException("The settings file changed before its numeric values could be corrected.");
            string? saved = repair.IsCorrupt ? Path.GetFileName(AtomicJsonFile.PreserveFile(path)) : null;
            AtomicJsonFile.ReplaceAllText(path, repair.Corrected, default);
            return saved;
        });
        _numericRepair = null;
        if (backup != null)
        {
            _numericRepairNotice = (backup, repair.Values);
            Log.Warning("Corrected numeric settings: {Settings}. Original saved as {Backup}", string.Join(", ", repair.Values), backup);
        }
        else Log.Information("Normalized settings: {Settings}", string.Join(", ", repair.Values));
    }

    private static SettingsNumericRepair? RepairNumericSettings(string json, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty(nameof(SchemaVersion), out JsonElement schema)
            && (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1))
            return null;

        JsonObject? corrected = null;
        bool isCorrupt = false;
        Dictionary<string, string> changes = new(StringComparer.Ordinal);
        JsonObject Result() => corrected ??= JsonNode.Parse(json)!.AsObject();

        void Set(JsonObject target, string name, JsonNode? value, string? prefix = null)
        {
            target[name] = value;
            changes[prefix + name] = (value?.ToJsonString() ?? "null");
        }

        bool TryCorrect(NumericRange range, JsonElement input, out JsonNode? value)
        {
            if (!range.TryCorrect(input, out value)) return false;
            isCorrupt |= range.HasInvalidType(input);
            return true;
        }

        if (root.TryGetProperty(nameof(Theme), out JsonElement storedTheme) && storedTheme.ValueKind == JsonValueKind.String
            && storedTheme.GetString() is { } rawTheme && ThemePreference.Normalize(rawTheme) is { } theme && rawTheme != theme)
            Set(Result(), nameof(Theme), JsonValue.Create(theme));

        // Scan only present keys for independent limits, including legacy aliases.
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (TryGetNumericRange(property.Name, out NumericRange range)
                && TryCorrect(range, property.Value, out JsonNode? value))
                Set(Result(), property.Name, value ?? NumericDefaults.Value[property.Name]?.DeepClone());
        }

        foreach (BooruListLayoutSettings.Field field in BooruListLayoutSettings.Fields)
        {
            string key = "BooruList" + field.Name;
            if (root.TryGetProperty(key, out JsonElement input)
                && TryCorrect(new NumericRange(field.Min, field.Max), input, out JsonNode? value))
                Set(Result(), key, value ?? JsonValue.Create(field.Read(BooruListLayoutSettings.Default)));
        }

        if (root.TryGetProperty(nameof(PersonalAppearance), out JsonElement appearance) && appearance.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in appearance.EnumerateObject())
                if (PersonalNumericRanges.TryGetValue(property.Name, out NumericRange range)
                    && TryCorrect(range, property.Value, out JsonNode? value))
                    Set(Result()[nameof(PersonalAppearance)]!.AsObject(), property.Name, value, nameof(PersonalAppearance) + ".");
        }

        if (root.TryGetProperty(nameof(DownloadsPostsLayout), out JsonElement postsLayout) && postsLayout.ValueKind == JsonValueKind.Object)
        {
            const string prefix = nameof(DownloadsPostsLayout) + ".";
            JsonObject Defaults() => NumericDefaults.Value[nameof(DownloadsPostsLayout)]!.AsObject();
            foreach (JsonProperty property in postsLayout.EnumerateObject())
                if (DownloadsPostsNumericRanges.TryGetValue(property.Name, out NumericRange range)
                    && TryCorrect(range, property.Value, out JsonNode? value))
                    Set(Result()[nameof(DownloadsPostsLayout)]!.AsObject(), property.Name, value ?? Defaults()[property.Name]?.DeepClone(), prefix);

            int ReadPostsInt(string key, int fallback)
            {
                if (changes.TryGetValue(prefix + key, out string? replacement)) return int.Parse(replacement, CultureInfo.InvariantCulture);
                if (postsLayout.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
                    return number;
                return fallback;
            }
            int minReply = ReadPostsInt(nameof(DownloadsPostsLayoutSettings.SideReplyMinWidth), DownloadsPostsLayoutSettings.SideReplyMinWidthDefault);
            int maxReply = ReadPostsInt(nameof(DownloadsPostsLayoutSettings.SideReplyMaxWidth), DownloadsPostsLayoutSettings.SideReplyMaxWidthDefault);
            if (maxReply < minReply)
                Set(Result()[nameof(DownloadsPostsLayout)]!.AsObject(), nameof(DownloadsPostsLayoutSettings.SideReplyMaxWidth), JsonValue.Create((long)minReply), prefix);
        }

        void RepairColumnNumbers(JsonElement source, Func<JsonObject> target, string prefix)
        {
            foreach (var (key, range) in new (string, NumericRange)[]
                { (nameof(ColumnWidths), new(24, 2000, Fractional: true)), (nameof(ColumnOrder), new(0, 63)) })
            {
                if (!source.TryGetProperty(key, out JsonElement columns) || columns.ValueKind != JsonValueKind.Object) continue;
                foreach (JsonProperty column in columns.EnumerateObject())
                    if (TryCorrect(range, column.Value, out JsonNode? value))
                        Set(target()[key]!.AsObject(), column.Name, value ?? JsonValue.Create(range.Minimum), prefix + key + ".");
            }
        }

        RepairColumnNumbers(root, Result, "");
        if (root.TryGetProperty(nameof(LayoutProfiles), out JsonElement profiles) && profiles.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty profile in profiles.EnumerateObject())
            {
                if (profile.Value.ValueKind != JsonValueKind.Object) continue;
                string prefix = nameof(LayoutProfiles) + "." + profile.Name + ".";
                JsonObject Profile() => Result()[nameof(LayoutProfiles)]![profile.Name]!.AsObject();
                if (profile.Value.TryGetProperty(nameof(ArchiveSplitWidth), out JsonElement width)
                    && TryCorrect(NumericRanges[nameof(ArchiveSplitWidth)], width, out JsonNode? value))
                    Set(Profile(), nameof(ArchiveSplitWidth), value ?? JsonValue.Create(ArchiveSplitWidthDefault), prefix);
                RepairColumnNumbers(profile.Value, Profile, prefix);
            }
        }

        // Respect bounds that depend on a companion setting. Only write a companion
        // when the resulting settings would otherwise fail validation.
        int ReadInt(string key)
        {
            if (changes.TryGetValue(key, out string? replacement)) return int.Parse(replacement, CultureInfo.InvariantCulture);
            if (root.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
                return number;
            return NumericDefaults.Value[key]!.GetValue<int>();
        }

        void SetIfDifferent(string key, int value)
        {
            if (ReadInt(key) != value) Set(Result(), key, JsonValue.Create((long)value));
        }

        int maximum = ReadInt(nameof(AdaptiveRecheckMaximumSeconds));
        int start = Math.Min(ReadInt(nameof(AdaptiveRecheckStartSeconds)), maximum);
        SetIfDifferent(nameof(AdaptiveRecheckStartSeconds), start);
        SetIfDifferent(nameof(AdaptiveRecheckMinimumSeconds), Math.Min(ReadInt(nameof(AdaptiveRecheckMinimumSeconds)), start));
        SetIfDifferent(nameof(BooruTabMinWidth), Math.Min(ReadInt(nameof(BooruTabMinWidth)), ReadInt(nameof(BooruTabMaxWidth))));

        BooruListLayoutSettings list = BooruListLayoutSettings.Default;
        foreach (BooruListLayoutSettings.Field field in BooruListLayoutSettings.Fields)
            list = field.Write(list, ReadInt("BooruList" + field.Name));
        int listMaximum = Math.Max(list.MinimumWidth, list.MaximumWidth);
        int mediumHeight = Math.Max(list.NarrowPreviewHeight, list.MediumPreviewHeight);
        int wideHeight = Math.Max(mediumHeight, list.WidePreviewHeight);
        int mediumFrom = Math.Max(list.MediumFrom, Math.Clamp(list.PreviewWidth, list.MinimumWidth, listMaximum) + 320);
        SetIfDifferent(nameof(BooruListMaximumWidth), listMaximum);
        SetIfDifferent(nameof(BooruListPreviewWidth), Math.Clamp(list.PreviewWidth, list.MinimumWidth, listMaximum));
        SetIfDifferent(nameof(BooruListMediumFrom), mediumFrom);
        SetIfDifferent(nameof(BooruListWideAbove), Math.Max(list.WideAbove, mediumFrom + 1));
        SetIfDifferent(nameof(BooruListMediumPreviewHeight), mediumHeight);
        SetIfDifferent(nameof(BooruListWidePreviewHeight), wideHeight);
        SetIfDifferent(nameof(BooruListNarrowRowHeight), Math.Max(list.NarrowRowHeight, list.NarrowPreviewHeight + BooruListLayoutSettings.MinimumNarrowFrameAndTags));
        SetIfDifferent(nameof(BooruListMediumRowHeight), Math.Max(list.MediumRowHeight, mediumHeight + BooruListLayoutSettings.MinimumFrameAndActions));
        SetIfDifferent(nameof(BooruListWideRowHeight), Math.Max(list.WideRowHeight, wideHeight + BooruListLayoutSettings.MinimumFrameAndActions));

        return corrected == null ? null : new(json, corrected.ToJsonString(),
            changes.Select(change => change.Key + " → " + change.Value).ToArray(), isCorrupt);
    }
}
