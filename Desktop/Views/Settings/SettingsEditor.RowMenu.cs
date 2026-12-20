using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Theming;

namespace MeowChan;

/// <summary>
/// The context menu of a row of the settings page (right-click on the row, Menu key or Shift+F10 inside it): reset the row's setting to its
/// default and copy the setting's id. The row is found the way the settings search finds rows, so both agree on what a setting is. A reset writes
/// the default into the draft like typing it would; nothing is saved until Save.
/// </summary>
public partial class SettingsEditor
{
    private ContextMenuHost? _rowMenu;
    private ContextMenuTarget? _rowTarget;
    private Dictionary<string, DefaultSetting>? _defaultSettings;

    /// <summary>One setting that can be reset: its input's name, whether the draft already holds the default, and how to write it.</summary>
    private sealed record DefaultSetting(string Input, Func<Config, bool> IsAtDefault, Action<Config> Apply, Func<Config, string> DefaultLabel);

    private static bool IsContextGesture(KeyEventArgs e) =>
        e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift
        || CommandBindings.Matches(e, "menu.context-open");

    /// <summary>The row menu host; read by tests and smokes.</summary>
    internal ContextMenuHost? RowMenuHost => _rowMenu;

    private ContextMenuBuilder? ComposeRowMenu() => _isClosed || _rowTarget?.Source is not Visual target ? null : ComposeRowMenu(target);

    /// <summary>The menu of the row that holds <paramref name="target"/> (null outside a row); also the test seam.</summary>
    internal ContextMenuBuilder? ComposeRowMenu(Visual target)
    {
        if (_isClosed || FindSettingRow(target) is not { } row) return null;
        Config defaults = ResetDefaults.Values;
        Dictionary<string, DefaultSetting> defaultsByInput = DefaultSettings();
        Control[] inputs = row.Element.GetSelfAndLogicalDescendants().OfType<Control>()
            .Where(input => IsSettingInput(input) && input.Name is { } name && defaultsByInput.ContainsKey(name)).ToArray();
        Visual[] targetPath = target.GetSelfAndVisualAncestors().ToArray();
        Control? chosenInput = inputs.FirstOrDefault(input => targetPath.Contains(input)
            || AutomationProperties.GetLabeledBy(input) is { } fieldLabel && targetPath.Contains(fieldLabel)) ?? inputs.FirstOrDefault();
        DefaultSetting? setting = chosenInput?.Name is { } inputName ? defaultsByInput[inputName] : null;
        SettingsRowMenu.ResetState state = setting == null ? SettingsRowMenu.ResetState.NoDefault
            : setting.IsAtDefault(defaults) ? SettingsRowMenu.ResetState.AtDefault : SettingsRowMenu.ResetState.Resettable;
        string? key = inputs.Length > 1 ? SettingsFieldId.FromInputName(chosenInput?.Name) : row.Key;
        string label = inputs.Length > 1 && chosenInput != null ? AutomationProperties.GetName(chosenInput) ?? row.Label : row.Label;
        return SettingsRowMenu.Compose(label, key, state,
            reset: () =>
            {
                if (setting == null || _isClosed || !IsEditable) return;
                using IDisposable modifiedBatch = BeginModifiedRefreshBatch();
                setting.Apply(defaults);
                ShowDraftResetStatus();
            },
            copyId: () => _ = CopySettingIdAsync(key ?? string.Empty),
            canReset: IsEditable);
    }

    private async System.Threading.Tasks.Task CopySettingIdAsync(string id)
    {
        if (await MenuClipboard.CopyAsync(this, id)) return;
        if (!_isClosed) SetErrorMessage("ctxmenu.copyFailed");
    }

    /// <summary>The innermost row of the settings search that holds the control: its element, label and id (the name of its input).</summary>
    internal (Control Element, string Label, string? Key)? FindSettingRow(Visual target)
    {
        Dictionary<Control, bool> memo = new();
        _inputMemo = memo;
        List<SearchEntryBuilder> entries;
        try { entries = ScanSearchEntries(); }
        finally { _inputMemo = null; }
        var ancestors = target.GetSelfAndVisualAncestors().ToHashSet();
        if (target is Control control)
            ancestors.UnionWith(control.GetSelfAndLogicalAncestors().OfType<Visual>());
        SearchEntryBuilder? best = null;
        int bestDepth = -1;
        foreach (SearchEntryBuilder entry in entries)
        {
            // A heading or a group title is not a setting; a row has an input and so a key (or at least an input to reset).
            if (entry.Element is TextBlock || entry.Element is Expander) continue;
            if (!ancestors.Contains(entry.Element)) continue;
            int depth = Math.Max(entry.Element.GetVisualAncestors().Count(), entry.Element.GetLogicalAncestors().Count());
            if (depth > bestDepth) { best = entry; bestDepth = depth; }
        }
        return best == null ? null : (best.Element, best.Label, best.Key);
    }

    private Dictionary<string, DefaultSetting> DefaultSettings() => _defaultSettings ??= new DefaultSetting[]
    {
            new(VideoHardwareDecodingInput.Name!, config => SelectedVideoDecoding?.Value == config.VideoHardwareDecoding,
                config => SelectVideoDecoding(config.VideoHardwareDecoding), config => ChoiceDefault(VideoHardwareDecodingInput, config.VideoHardwareDecoding)),
            Number(RecheckTimerInput, () => RecheckTimer, value => RecheckTimer = value, config => config.RecheckTimer),
            Flag(AdaptiveRecheckEnabledInput, () => AdaptiveRecheckEnabled, value => AdaptiveRecheckEnabled = value, config => config.AdaptiveRecheckEnabled),
            Number(AdaptiveRecheckStartSecondsInput, () => AdaptiveRecheckStartSeconds, value => AdaptiveRecheckStartSeconds = value, config => config.AdaptiveRecheckStartSeconds),
            Number(AdaptiveRecheckMinimumSecondsInput, () => AdaptiveRecheckMinimumSeconds, value => AdaptiveRecheckMinimumSeconds = value, config => config.AdaptiveRecheckMinimumSeconds),
            Number(AdaptiveRecheckMaximumSecondsInput, () => AdaptiveRecheckMaximumSeconds, value => AdaptiveRecheckMaximumSeconds = value, config => config.AdaptiveRecheckMaximumSeconds),
            Flag(CheckInactiveMediaOnlyOnChangeInput, () => CheckInactiveMediaOnlyOnChange, value => CheckInactiveMediaOnlyOnChange = value, config => config.CheckInactiveMediaOnlyOnChange),
            Flag(SaveArchiveThumbnailsWhenOriginalMissingInput, () => SaveArchiveThumbnailsWhenOriginalMissing, value => SaveArchiveThumbnailsWhenOriginalMissing = value, config => config.SaveArchiveThumbnailsWhenOriginalMissing),
            Number(CompletedMediaVerificationHoursInput, () => CompletedMediaVerificationHours, value => CompletedMediaVerificationHours = value, config => config.CompletedMediaVerificationHours),
            Number(CompletedMediaVerificationsPerMinuteInput, () => CompletedMediaVerificationsPerMinute, value => CompletedMediaVerificationsPerMinute = value, config => config.CompletedMediaVerificationsPerMinute),
            Number(BulkRetryConfirmTargetsInput, () => BulkRetryConfirmTargets, value => BulkRetryConfirmTargets = value, config => config.BulkRetryConfirmTargets),
            Number(MediaVerificationHistoryLimitInput, () => MediaVerificationHistoryLimit, value => MediaVerificationHistoryLimit = value, config => config.MediaVerificationHistoryLimit),
            Number(ParallelDownloadsInput, () => MaxParallelDownloads, value => MaxParallelDownloads = value, config => config.MaxParallelDownloads),
            Number(ParallelDownloadsSafetyInput, () => ParallelDownloadsSafetyLimit, value => ParallelDownloadsSafetyLimit = value, config => config.ParallelDownloadsSafetyLimit),
            Number(ParallelDownloadsPerSourceInput, () => ParallelDownloadsPerSource, value => ParallelDownloadsPerSource = value, config => config.ParallelDownloadsPerSource),
            Number(BandwidthInput, () => BandwidthLimiterMB, value => BandwidthLimiterMB = value, config => config.BandwidthLimiter / (1024m * 1024m)),
            Number(ReserveInput, () => MinimumFreeSpaceGiB, value => MinimumFreeSpaceGiB = value, config => config.MinimumFreeSpaceGiB),
            Number(ProductionWorkersInput, () => ProductionWorkers, value => ProductionWorkers = value, config => config.PluginMaximumProductionWorkers),
            Number(WorkerIdleMinutesInput, () => WorkerIdleMinutes, value => WorkerIdleMinutes = value, config => config.PluginWorkerIdleMinutes),
            Number(SourceHeapMiBInput, () => SourceHeapMiB, value => SourceHeapMiB = value, config => config.PluginSourceHeapMiB),
            Number(FilterHeapMiBInput, () => FilterHeapMiB, value => FilterHeapMiB = value, config => config.PluginFilterHeapMiB),
            Number(TagSuggestionConfidencePercentInput, () => TagSuggestionConfidencePercent, value => TagSuggestionConfidencePercent = value, config => config.TagSuggestionConfidencePercent),
            Number(TagSuggestionStoreMiBInput, () => TagSuggestionStoreMiB, value => TagSuggestionStoreMiB = value, config => config.TagSuggestionStoreMiB),
            Number(LocalTaggerManifestKiBInput, () => LocalTaggerManifestKiB, value => LocalTaggerManifestKiB = value, config => config.LocalTaggerManifestKiB),
            Number(LocalTaggerWeightsMiBInput, () => LocalTaggerWeightsMiB, value => LocalTaggerWeightsMiB = value, config => config.LocalTaggerWeightsMiB),
            Number(LocalTaggerInputTensorMiBInput, () => LocalTaggerInputTensorMiB, value => LocalTaggerInputTensorMiB = value, config => config.LocalTaggerInputTensorMiB),
            Number(BooruCatalogMiBInput, () => BooruCatalogMiB, value => BooruCatalogMiB = value, config => config.BooruCatalogLimitMiB),
            Flag(RestoreBooruSearchTabsInput, () => RestoreBooruSearchTabs, value => RestoreBooruSearchTabs = value, config => config.RestoreBooruSearchTabs),
            Text(BooruTabTitleFormatInput, () => BooruTabTitleFormat, value => BooruTabTitleFormat = value, config => config.BooruTabTitleFormat),
            Text(BooruTabSourcePrefixInput, () => BooruTabSourcePrefix, value => BooruTabSourcePrefix = value, _ => string.Empty),
            Number(BooruSearchPagesInput, () => BooruSearchPages, value => BooruSearchPages = value, config => config.BooruSearchPages),
            Number(BooruLocalTagSuggestionCountInput, () => BooruLocalTagSuggestionCount, value => BooruLocalTagSuggestionCount = value, config => config.BooruLocalTagSuggestionCount),
            Number(BooruClosedTabsDepthInput, () => BooruClosedTabsDepth, value => BooruClosedTabsDepth = value, config => config.BooruClosedTabsDepth),
            Number(BooruTabMinWidthInput, () => BooruTabMinWidth, value => BooruTabMinWidth = value, config => config.BooruTabMinWidth),
            Number(BooruTabMaxWidthInput, () => BooruTabMaxWidth, value => BooruTabMaxWidth = value, config => config.BooruTabMaxWidth),
            Number(BooruSearchPostsPerPageInput, () => BooruSearchPostsPerPage, value => BooruSearchPostsPerPage = value, config => config.BooruSearchPostsPerPage),
            Number(BooruPreviewRetriesInput, () => BooruPreviewRetries, value => BooruPreviewRetries = value, config => config.BooruPreviewRetries),
            Number(BooruPreviewBackoffSecondsInput, () => BooruPreviewBackoffSeconds, value => BooruPreviewBackoffSeconds = value, config => config.BooruPreviewBackoffSeconds),
            Number(BooruSavedTabsInput, () => BooruSavedTabs, value => BooruSavedTabs = value, config => config.BooruSavedTabs),
            Number(BooruSavedResultsPerTabInput, () => BooruSavedResultsPerTab, value => BooruSavedResultsPerTab = value, config => config.BooruSavedResultsPerTab),
            Number(BooruActiveTabPreviewKiBInput, () => BooruActiveTabPreviewKiB, value => BooruActiveTabPreviewKiB = value, config => config.BooruActiveTabPreviewKiB),
            Number(BooruOtherTabPreviewKiBInput, () => BooruOtherTabPreviewKiB, value => BooruOtherTabPreviewKiB = value, config => config.BooruOtherTabPreviewKiB),
            Number(BooruSearchTabsInput, () => BooruSearchTabs, value => BooruSearchTabs = value, config => config.BooruSearchTabs),
            Number(BooruGallerySampleMiBInput, () => BooruGallerySampleMiB, value => BooruGallerySampleMiB = value, config => config.BooruGallerySampleMiB),
            Number(BooruVideoAutoplayMaxMiBInput, () => BooruVideoAutoplayMaxMiB, value => BooruVideoAutoplayMaxMiB = value,
                config => config.BooruVideoAutoplayMaxMiB),
            Number(BooruGalleryCacheMiBInput, () => BooruGalleryCacheMiB, value => BooruGalleryCacheMiB = value, config => config.BooruGalleryCacheMiB),
            Number(BooruPreviewCacheMiBInput, () => BooruPreviewCacheMiB, value => BooruPreviewCacheMiB = value, config => config.BooruPreviewCacheMiB),
            Number(BooruGalleryMaximumPixelsInput, () => BooruGalleryMaximumPixels, value => BooruGalleryMaximumPixels = value, config => config.BooruGalleryMaximumPixels),
            Number(BooruGalleryMaximumWidthInput, () => BooruGalleryMaximumWidth, value => BooruGalleryMaximumWidth = value, config => config.BooruGalleryMaximumWidth),
            Number(BooruGalleryTimeoutSecondsInput, () => BooruGalleryTimeoutSeconds, value => BooruGalleryTimeoutSeconds = value, config => config.BooruGalleryTimeoutSeconds),
            Flag(BooruGalleryDockOpenInput, () => BooruGalleryDockOpen, value => BooruGalleryDockOpen = value, config => config.BooruGalleryDockOpen),
            new(BooruGalleryDockViewInput.Name!, config => BooruGalleryDockViewIndex == (config.BooruGalleryDockView == BooruGalleryDockView.List ? 1 : 0),
                config => BooruGalleryDockViewIndex = config.BooruGalleryDockView == BooruGalleryDockView.List ? 1 : 0,
                config => IndexedDefault(BooruGalleryDockViewInput, config.BooruGalleryDockView == BooruGalleryDockView.List ? 1 : 0)),
            Number(BooruGalleryDockHeightInput, () => BooruGalleryDockHeight, value => BooruGalleryDockHeight = value, config => config.BooruGalleryDockHeight),
            Number(PrivateTagLimitInput, () => PrivateTagLimit, value => PrivateTagLimit = value, config => config.PrivateTagLimit),
            Number(PrivateTagFileMiBInput, () => PrivateTagFileMiB, value => PrivateTagFileMiB = value, config => config.PrivateTagFileLimitMiB),
            Number(PrivateTagCustomKindLimitInput, () => PrivateTagCustomKindLimit, value => PrivateTagCustomKindLimit = value, config => config.PrivateTagCustomKindLimit),
            Number(PrivateTagParentLimitInput, () => PrivateTagParentLimit, value => PrivateTagParentLimit = value, config => config.PrivateTagParentLimit),
            Number(SavedMediaFilterLimitInput, () => SavedMediaFilterLimit, value => SavedMediaFilterLimit = value, config => config.SavedMediaFilterLimit),
            Number(MediaIndexCacheMiBInput, () => MediaIndexCacheMiB, value => MediaIndexCacheMiB = value, config => config.MediaIndexCacheLimitMiB),
            Number(WriterManifestCacheMiBInput, () => WriterManifestCacheMiB, value => WriterManifestCacheMiB = value, config => config.WriterManifestCacheMiB),
            Number(JournalStartupCacheMiBInput, () => JournalStartupCacheMiB, value => JournalStartupCacheMiB = value, config => config.JournalStartupCacheMiB),
            Number(FavoriteEntryLimitInput, () => FavoriteEntryLimit, value => FavoriteEntryLimit = value, config => config.FavoriteEntryLimit),
            Number(FavoriteFileLimitMiBInput, () => FavoriteFileLimitMiB, value => FavoriteFileLimitMiB = value, config => config.FavoriteFileLimitMiB),
            Number(PostBookmarkLimitInput, () => PostBookmarkLimit, value => PostBookmarkLimit = value, config => config.PostBookmarkLimit),
            Number(SavedSearchLimitInput, () => SavedSearchLimit, value => SavedSearchLimit = value, config => config.SavedSearchLimit),
            Number(ReaderGroupLimitInput, () => ReaderGroupLimit, value => ReaderGroupLimit = value, config => config.ReaderGroupLimit),
            Number(SourcesWatchPreviewRowsInput, () => SourcesWatchPreviewRows, value => SourcesWatchPreviewRows = value, config => config.SourcesWatchPreviewRows),
            Number(ExportConfirmFilesInput, () => ExportConfirmFiles, value => ExportConfirmFiles = value, config => config.ExportConfirmFiles),
            Number(ExportConfirmGiBInput, () => ExportConfirmGiB, value => ExportConfirmGiB = value, config => config.ExportConfirmGiB),
            Number(PosterCacheLimitMiBInput, () => PosterCacheLimitMiB, value => PosterCacheLimitMiB = value, config => config.PosterCacheLimitMiB),
            Number(PosterCacheFileLimitInput, () => PosterCacheFileLimit, value => PosterCacheFileLimit = value, config => config.PosterCacheFileLimit),
            Number(AudioProbeCacheLimitMiBInput, () => AudioProbeCacheLimitMiB, value => AudioProbeCacheLimitMiB = value, config => config.AudioProbeCacheLimitMiB),
            Number(AudioProbeCacheEntriesInput, () => AudioProbeCacheEntries, value => AudioProbeCacheEntries = value, config => config.AudioProbeCacheEntries),
            Number(ThumbnailCacheTilesInput, () => ThumbnailCacheTiles, value => ThumbnailCacheTiles = value, config => config.ThumbnailCacheTiles),
            Number(ClipboardUrlLimitInput, () => ClipboardUrlLimit, value => ClipboardUrlLimit = value, config => config.ClipboardUrlLimit),
            Number(ClipboardTextLimitKiBInput, () => ClipboardTextLimitKiB, value => ClipboardTextLimitKiB = value, config => config.ClipboardTextLimitKiB),
            Number(GalleryImageCacheMiBInput, () => GalleryImageCacheMiB, value => GalleryImageCacheMiB = value, config => config.GalleryImageCacheMiB),
            Choice(HeaderTaglineInput, () => SelectedHeaderTagline?.Value,
                value => SelectedHeaderTagline = Choice(HeaderTaglineChoices, value), config => config.HeaderTagline),
            Number(HeaderTaglineIntervalMinutesInput, () => HeaderTaglineIntervalMinutes, value => HeaderTaglineIntervalMinutes = value, config => config.HeaderTaglineIntervalMinutes),
            Number(GalleryPreloadAheadInput, () => GalleryPreloadAhead, value => GalleryPreloadAhead = value, config => config.GalleryPreloadAhead),
            Number(GalleryPreloadBehindInput, () => GalleryPreloadBehind, value => GalleryPreloadBehind = value, config => config.GalleryPreloadBehind),
            Number(ImageTileDiskCacheMiBInput, () => ImageTileDiskCacheMiB, value => ImageTileDiskCacheMiB = value, config => config.ImageTileDiskCacheMiB),
            Number(PixelBufferReleaseSecondsInput, () => PixelBufferReleaseSeconds, value => PixelBufferReleaseSeconds = value, config => config.PixelBufferReleaseSeconds),
            Number(ViewerBackdropCacheEntriesInput, () => ViewerBackdropCacheEntries, value => ViewerBackdropCacheEntries = value, config => config.ViewerBackdropCacheEntries),
            Number(ImportMaxFilesPerBatchInput, () => ImportMaxFilesPerBatch, value => ImportMaxFilesPerBatch = value, config => config.ImportMaxFilesPerBatch),
            Number(ImportMaxBatchGiBInput, () => ImportMaxBatchGiB, value => ImportMaxBatchGiB = value, config => config.ImportMaxBatchGiB),
            Number(ImportMaxFileMiBInput, () => ImportMaxFileMiB, value => ImportMaxFileMiB = value, config => config.ImportMaxFileMiB),
            Number(ImportMaxTotalFilesInput, () => ImportMaxTotalFiles, value => ImportMaxTotalFiles = value, config => config.ImportMaxTotalFiles),
            Number(ImportMaxTagsPerBatchInput, () => ImportMaxTagsPerBatch, value => ImportMaxTagsPerBatch = value, config => config.ImportMaxTagsPerBatch),
            Number(ImportMaxBatchesInput, () => ImportMaxBatches, value => ImportMaxBatches = value, config => config.ImportMaxBatches),
            Text(YtDlpExecutablePathInput, () => YtDlpExecutablePath, value => { YtDlpExecutablePath = value; ClearYtDlpPathError(); }, config => config.YtDlpExecutablePath ?? string.Empty),
            Number(YtDlpSocketTimeoutSecondsInput, () => YtDlpSocketTimeoutSeconds, value => YtDlpSocketTimeoutSeconds = value, config => config.YtDlpSocketTimeoutSeconds),
            Number(MediaIndexMaxEntriesInput, () => MediaIndexMaxEntries, value => MediaIndexMaxEntries = value, config => config.MediaIndexMaxEntries),
            Number(MediaIndexMaxThreadsInput, () => MediaIndexMaxThreads, value => MediaIndexMaxThreads = value, config => config.MediaIndexMaxThreads),
            Number(ImportCatalogLimitMiBInput, () => ImportCatalogLimitMiB, value => ImportCatalogLimitMiB = value, config => config.ImportCatalogLimitMiB),
            Number(ShutdownTimeLimitSecondsInput, () => ShutdownTimeLimitSeconds, value => ShutdownTimeLimitSeconds = value, config => config.ShutdownTimeLimitSeconds),
            Number(GallerySlideshowSecondsInput, () => GallerySlideshowSeconds, value => GallerySlideshowSeconds = value, config => config.GallerySlideshowSeconds),
            Number(SidebarPreviewMaximumPixelsInput, () => SidebarPreviewMaximumMegapixels, value => SidebarPreviewMaximumMegapixels = value, config => config.SidebarPreviewMaximumPixels / PixelsPerMegapixel),
            Number(ReaderFocusedPostTopPaddingPercentInput, () => ReaderFocusedPostTopPaddingPercent, value => ReaderFocusedPostTopPaddingPercent = value, config => config.ReaderFocusedPostTopPaddingPercent),
            Flag(RestoreSessionInput, () => SaveUrlsOnExit, value => SaveUrlsOnExit = value, config => config.SaveUrlsOnExit),
            Flag(BoardAdmissionWizardInput, () => ShowBoardAdmissionWizard, value => ShowBoardAdmissionWizard = value, config => config.ShowBoardAdmissionWizard),
            Flag(MinimizeToTrayInput, () => MinimizeToTray, value => MinimizeToTray = value, config => config.MinimizeToTray),
            Flag(CloseToTrayInput, () => CloseToTray, value => CloseToTray = value, config => config.CloseToTray),
            Flag(StartInTrayInput, () => StartInTray, value => StartInTray = value, config => config.StartInTray),
            new(CompactDensityInput.Name!, _ => !HasPersonalDraftChoice(PersonalAppearanceArea.Density),
                _ => ResetPersonalAppearanceDraft(PersonalAppearanceArea.Density), _ => Texts.T("settings.modified.off")),
            Flag(ShowTitleBarStatusInput, () => ShowTitleBarStatus, value => ShowTitleBarStatus = value, config => config.ShowTitleBarStatus),
            Flag(ShowTitleBarGraphInput, () => ShowTitleBarGraph, value => ShowTitleBarGraph = value, config => config.ShowTitleBarGraph),
            Flag(ShowTitleBarNetworkInput, () => ShowTitleBarNetwork, value => ShowTitleBarNetwork = value, config => config.ShowTitleBarNetwork),
            Flag(ShowTitleBarDiskInput, () => ShowTitleBarDisk, value => ShowTitleBarDisk = value, config => config.ShowTitleBarDisk),
            Flag(ShowTitleBarDownloadsInput, () => ShowTitleBarDownloads, value => ShowTitleBarDownloads = value, config => config.ShowTitleBarDownloads),
            Flag(ShowTitleBarProblemsInput, () => ShowTitleBarProblems, value => ShowTitleBarProblems = value, config => config.ShowTitleBarProblems),
            Flag(FooterIconsOnlyInput, () => FooterIconsOnly, value => FooterIconsOnly = value, config => config.FooterIconsOnly),
            Flag(RememberReadingPositionInput, () => RememberReadingPosition, value => RememberReadingPosition = value, config => config.RememberReadingPosition),
            Flag(SubmitUrlsOnPasteInput, () => SubmitUrlsOnPaste, value => SubmitUrlsOnPaste = value, config => config.SubmitUrlsOnPaste),
            Flag(MeowChanInput, () => MeowChanInput.IsChecked == true, value => MeowChanInput.IsChecked = value, config => config.EnableMeowChan),
            Flag(MeowOpenInput, () => MeowOpenInput.IsChecked == true, value => MeowOpenInput.IsChecked = value, config => config.EnableMeowOpen),
            Flag(MeowAddInput, () => MeowAddInput.IsChecked == true, value => MeowAddInput.IsChecked = value, config => config.EnableMeowAdd),
            Number(CustomSchemeCountInput, () => CustomSchemeCountInput.Value, value => CustomSchemeCountInput.Value = value, config => config.CustomSchemeCount),
            Number(CustomSchemeLengthInput, () => CustomSchemeLengthInput.Value, value => CustomSchemeLengthInput.Value = value, config => config.CustomSchemeLength),
            Flag(AcceptBrowserLinksInput, () => AcceptBrowserLinks, value => AcceptBrowserLinks = value, config => config.AcceptBrowserLinks),
            Flag(MonitorClipboardUrlsInput, () => MonitorClipboardUrls, value => MonitorClipboardUrls = value, config => config.MonitorClipboardUrls),
            Flag(AutomaticUpdatesInput, () => AutomaticUpdateChecks, value => AutomaticUpdateChecks = value, config => config.AutomaticUpdateChecks),
            Flag(PrereleaseUpdatesInput, () => IncludePrereleaseUpdates, value => IncludePrereleaseUpdates = value, config => config.IncludePrereleaseUpdates),
            Number(UpdateIntervalInput, () => UpdateIntervalHours, value => UpdateIntervalHours = value, config => config.UpdateIntervalHours),
            Number(UpdateRetryInput, () => UpdateRetryMinutes, value => UpdateRetryMinutes = value, config => config.UpdateRetryMinutes),
            new(ToastPositionInput.Name!, config => ToastPositionIndex == (int)config.ToastPosition, config => ToastPositionIndex = (int)config.ToastPosition,
                config => IndexedDefault(ToastPositionInput, (int)config.ToastPosition)),
            new(DownloadToastLevelInput.Name!, config => DownloadToastLevelIndex == (int)config.DownloadToastLevel, config => DownloadToastLevelIndex = (int)config.DownloadToastLevel,
                config => IndexedDefault(DownloadToastLevelInput, (int)config.DownloadToastLevel)),
            new(LibraryToastLevelInput.Name!, config => LibraryToastLevelIndex == (int)config.LibraryToastLevel, config => LibraryToastLevelIndex = (int)config.LibraryToastLevel,
                config => IndexedDefault(LibraryToastLevelInput, (int)config.LibraryToastLevel)),
            new(SourceToastLevelInput.Name!, config => SourceToastLevelIndex == (int)config.SourceToastLevel, config => SourceToastLevelIndex = (int)config.SourceToastLevel,
                config => IndexedDefault(SourceToastLevelInput, (int)config.SourceToastLevel)),
            new(ApplicationToastLevelInput.Name!, config => ApplicationToastLevelIndex == (int)config.ApplicationToastLevel, config => ApplicationToastLevelIndex = (int)config.ApplicationToastLevel,
                config => IndexedDefault(ApplicationToastLevelInput, (int)config.ApplicationToastLevel)),
            Number(ToastVisibleCountInput, () => ToastVisibleCount, value => ToastVisibleCount = value, config => config.ToastVisibleCount),
            Number(ToastMinimumWidthInput, () => ToastMinimumWidth, value => ToastMinimumWidth = value, config => config.ToastMinimumWidth),
            Number(ToastMaximumWidthInput, () => ToastMaximumWidth, value => ToastMaximumWidth = value, config => config.ToastMaximumWidth),
            Flag(InformationNotificationsInput, () => ShowInformationNotifications, value => ShowInformationNotifications = value, config => config.ShowInformationNotifications),
            Number(ReaderFindHistoryLimitInput, () => ReaderFindHistoryLimit, value => ReaderFindHistoryLimit = value,
                config => config.ReaderFindHistoryLimit),
            Number(ReaderTagQuickSuggestionLimitInput, () => ReaderTagQuickSuggestionLimit, value => ReaderTagQuickSuggestionLimit = value,
                config => config.ReaderTagQuickSuggestionLimit),
            Number(WorkViewSwitchNoticeSecondsInput, () => WorkViewSwitchNoticeSeconds, value => WorkViewSwitchNoticeSeconds = value,
                config => config.WorkViewSwitchNoticeSeconds),
            Flag(SystemNotifyDownloadsInput, () => SystemNotifyDownloads, value => SystemNotifyDownloads = value, config => config.SystemNotifyDownloads),
            Flag(SystemNotifyImportsInput, () => SystemNotifyImports, value => SystemNotifyImports = value, config => config.SystemNotifyImports),
            Flag(SystemNotifyExportsInput, () => SystemNotifyExports, value => SystemNotifyExports = value, config => config.SystemNotifyExports),
            Flag(SystemNotificationsOnlyWhenInBackgroundInput, () => SystemNotificationsOnlyWhenInBackground,
                value => SystemNotificationsOnlyWhenInBackground = value, config => config.SystemNotificationsOnlyWhenInBackground),
            Number(SystemNotificationsMinIntervalMinutesInput, () => SystemNotificationsMinIntervalMinutes, value => SystemNotificationsMinIntervalMinutes = value,
                config => config.SystemNotificationsMinIntervalMinutes),
            Flag(SystemNotificationQuietHoursEnabledInput, () => SystemNotificationQuietHoursEnabled, value => SystemNotificationQuietHoursEnabled = value,
                config => config.SystemNotificationQuietHoursEnabled),
            Text(SystemNotificationQuietHoursStartInput, () => SystemNotificationQuietHoursStart, value => SystemNotificationQuietHoursStart = value,
                config => config.SystemNotificationQuietHoursStart),
            Text(SystemNotificationQuietHoursEndInput, () => SystemNotificationQuietHoursEnd, value => SystemNotificationQuietHoursEnd = value,
                config => config.SystemNotificationQuietHoursEnd),
            Flag(ShowShortcutHelpInput, () => ShowShortcutHelp, value => ShowShortcutHelp = value, config => config.ShowShortcutHelp),
            Flag(TileHoverPreviewInput, () => TileHoverPreview, value => TileHoverPreview = value, config => config.TileHoverPreview),
            Flag(MediaFocusHidesHeaderInput, () => MediaFocusHidesHeader, value => MediaFocusHidesHeader = value, config => config.MediaFocusHidesHeader),
            Number(FullscreenHeaderHideDelayMsInput, () => FullscreenHeaderHideDelayMs, value => FullscreenHeaderHideDelayMs = value,
                config => config.FullscreenHeaderHideDelayMs),
            Choice(ReaderExpandRepliesInput, () => ReaderExpandReplies, value => ReaderExpandReplies = value, config => config.ReaderReplyExpansion),
            Flag(ReaderNavigationShowPositionInput, () => ReaderNavigationShowPosition, value => ReaderNavigationShowPosition = value, config => config.ReaderNavigationShowPosition),
            Flag(GalleryFilmstripFlagFavoriteInput, () => GalleryFilmstripFlagFavorite, value => GalleryFilmstripFlagFavorite = value, config => config.GalleryFilmstripFlagFavorite),
            Flag(GalleryFilmstripFlagRatingInput, () => GalleryFilmstripFlagRating, value => GalleryFilmstripFlagRating = value, config => config.GalleryFilmstripFlagRating),
            Choice(GalleryFilmstripFlagUntaggedInput, () => SelectedGalleryFilmstripFlagUntagged?.Value, value => SelectedGalleryFilmstripFlagUntagged = GalleryFilmstripFlagUntaggedChoices.FirstOrDefault(item => item.Value == value) ?? SelectedGalleryFilmstripFlagUntagged, config => config.GalleryFilmstripFlagUntagged),
            Choice(GalleryBackgroundInput, () => SelectedGalleryBackground?.Value,
                value => SelectedGalleryBackground = GalleryBackgroundChoices.FirstOrDefault(item => item.Value == value), config => config.GalleryBackground),
            Choice(GalleryWheelModeInput, () => SelectedGalleryWheelMode?.Value, value => SelectedGalleryWheelMode = GalleryWheelModeChoices.FirstOrDefault(item => item.Value == value) ?? SelectedGalleryWheelMode, config => config.GalleryWheelMode),
            Choice(ReaderNavigationModeInput, () => SelectedReaderNavigationMode?.Value, value => SelectedReaderNavigationMode = ReaderNavigationModeChoices.FirstOrDefault(item => item.Value == value) ?? SelectedReaderNavigationMode, config => config.ReaderNavigationMode),
            Number(MediaSidebarInfoMaximumShareInput, () => MediaSidebarInfoMaximumShare, value => MediaSidebarInfoMaximumShare = value, config => config.MediaSidebarInfoMaximumShare),
            Choice(MediaSidebarInfoInput, () => SelectedMediaSidebarInfo?.Value, value => SelectedMediaSidebarInfo = MediaSidebarInfoChoices.First(item => item.Value == value), config => config.SidebarFactsVisible ? "Always" : "Off"),
            Choice(ThemeInput, () => SelectedTheme?.Value, value => SelectedTheme = ThemeChoices.FirstOrDefault(item => item.Value == value) ?? SelectedTheme, config => config.Theme),
            Choice(IconPackInput, () => SelectedIconPack?.Value, value => SelectedIconPack = Choice(IconPackChoices, value), config => config.IconPreference),
            Choice(WindowBorderColorInput, () => SelectedWindowBorderColor?.Value, value => SelectedWindowBorderColor = Choice(WindowBorderColorChoices, value), config => config.WindowBorderColor),
            Choice(WindowMaterialInput, () => SelectedWindowMaterial?.Value, value => SelectWindowMaterial(WindowMaterialChoices.First(item => item.Value == value)), config => config.WindowMaterial),
            Flag(WindowMaterialTitleBarInput, () => WindowMaterialTitleBar, value => WindowMaterialTitleBar = value,
                config => (config.WindowMaterialZoneMask & WindowMaterialZones.TitleBar) != 0),
            Flag(WindowMaterialNavigationInput, () => WindowMaterialNavigation, value => WindowMaterialNavigation = value,
                config => (config.WindowMaterialZoneMask & WindowMaterialZones.Navigation) != 0),
            Flag(WindowMaterialDocksInput, () => WindowMaterialDocks, value => WindowMaterialDocks = value,
                config => (config.WindowMaterialZoneMask & WindowMaterialZones.Docks) != 0),
            Flag(WindowMaterialSettingsAndAboutInput, () => WindowMaterialSettingsAndAbout, value => WindowMaterialSettingsAndAbout = value,
                config => (config.WindowMaterialZoneMask & WindowMaterialZones.SettingsAndAbout) != 0),
            new(WindowMaterialOpacityInput.Name!, config => WindowMaterialOpacity == config.WindowMaterialOpacity, config => WindowMaterialOpacity = config.WindowMaterialOpacity, config => config.WindowMaterialOpacity.ToString(Texts.Culture)),
            Flag(WindowMaterialGrainInput, () => WindowMaterialGrain, value => WindowMaterialGrain = value, config => config.WindowMaterialGrain),
            Flag(WindowMaterialPauseDuringActivityInput, () => WindowMaterialPauseDuringActivity,
                value => WindowMaterialPauseDuringActivity = value, config => config.WindowMaterialPauseDuringActivity),
            new(WindowMaterialRestoreDelayInput.Name!, config => WindowMaterialRestoreDelayMs == config.WindowMaterialRestoreDelayMs,
                config => WindowMaterialRestoreDelayMs = config.WindowMaterialRestoreDelayMs, config => config.WindowMaterialRestoreDelayMs.ToString(Texts.Culture)),
            Choice(AnimationsInput, () => SelectedAnimations?.Value, value => SelectedAnimations = AnimationsChoices.FirstOrDefault(item => item.Value == value) ?? SelectedAnimations, config => config.Animations),
            new(DensityPercentInput.Name!, _ => PersonalAppearanceDraft.DensityPercent == null
                && ReadAppearanceNumber(DensityPercentInput) == Desktop.Theming.PersonalAppearance.DensityPercentDefault, _ => ResetDensityPercentDraft(), _ => Desktop.Theming.PersonalAppearance.DensityPercentDefault.ToString(Texts.Culture)),
            new(ShapePercentInput.Name!, _ => !HasPersonalDraftChoice(PersonalAppearanceArea.Shape), _ => ResetShapePercentDraft(), _ => Desktop.Theming.PersonalAppearance.ShapePercentDefault.ToString(Texts.Culture)),
            Number(UiTextPercentInput, () => UiTextPercent, value => UiTextPercent = value, config => config.UiTextPercent),
            Number(SettingsContentMaxWidthInput, () => SettingsContentMaxWidth, value => SettingsContentMaxWidth = value, config => config.SettingsContentMaxWidth),
            Number(MotionDurationPercentInput, () => MotionDurationPercent, value => MotionDurationPercent = value, config => config.MotionDurationPercent),
            Choice(UiFontInput, () => SelectedUiFont?.Value, value => SelectedUiFont = Choice(UiFontChoices, value), config => config.PersonalAppearance.UiFontFamily ?? string.Empty),
            Choice(ReadingFontInput, () => SelectedReadingFont?.Value, value => SelectedReadingFont = Choice(ReadingFontChoices, value), config => config.PersonalAppearance.ReadingFontFamily ?? string.Empty),
            Choice(MonoFontInput, () => SelectedMonoFont?.Value, value => SelectedMonoFont = Choice(MonoFontChoices, value), config => config.PersonalAppearance.MonoFontFamily ?? string.Empty),
            Choice(MotionEasingInput, () => SelectedMotionEasing?.Value, value => SelectedMotionEasing = Choice(MotionEasingChoices, value), config => config.MotionEasing),
            Flag(MotionFeedbackInput, () => MotionFeedback, value => MotionFeedback = value, config => config.MotionCategories.Feedback),
            Flag(MotionSurfacesInput, () => MotionSurfaces, value => MotionSurfaces = value, config => config.MotionCategories.Surfaces),
            Flag(MotionContentInput, () => MotionContent, value => MotionContent = value, config => config.MotionCategories.Content),
            Choice(OverlayDepthInput, () => SelectedOverlayDepth?.Value, value => SelectedOverlayDepth = Choice(OverlayDepthChoices, value), config => config.OverlayDepth.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Choice(WorkspaceModeInput, () => SelectedWorkspaceMode?.Value, value => SelectedWorkspaceMode = WorkspaceChoices.FirstOrDefault(item => item.Value == value) ?? SelectedWorkspaceMode, config => config.WorkspaceMode),
            new(ReadingFontSizeInput.Name!, config => string.Equals(SelectedReadingFontSize?.Value, config.ReadingFontSize, StringComparison.Ordinal)
                && PersonalAppearanceDraft.ReaderFontDip == null
                && !NumberDraftChanged(ReaderFontDipInput, ReaderFontDip, (decimal)config.EffectiveReaderFontDip), ResetReadingFontSizeRowDraft,
                config => ChoiceDefault(ReadingFontSizeInput, config.ReadingFontSize)),
            Number(ReaderFontDipInput, () => ReaderFontDip, value => ReaderFontDip = value, config => (decimal)config.EffectiveReaderFontDip),
            Number(ReaderLineHeightPercentInput, () => ReaderLineHeightPercent, value => ReaderLineHeightPercent = value, config => config.EffectiveReaderLineHeightPercent),
            Choice(ReaderColorSchemeInput, () => SelectedReaderColorScheme?.Value, value => SelectedReaderColorScheme = Choice(ReaderColorSchemeChoices, value), config => config.ReaderColorScheme),
            Choice(ReaderPostWidthInput, () => SelectedReaderPostWidth?.Value, value => SelectedReaderPostWidth = ReaderPostWidthChoices.FirstOrDefault(item => item.Value == value) ?? SelectedReaderPostWidth, config => config.ReaderPostWidth),
            Choice(StatsHeaderGraphInput, () => SelectedStatsHeaderGraph?.Value, value => SelectedStatsHeaderGraph = StatsHeaderGraphChoices.FirstOrDefault(item => item.Value == value) ?? SelectedStatsHeaderGraph, config => config.StatsHeaderGraph),
            Number(PerfSampleIntervalMsInput, () => PerfSampleIntervalMs, value => PerfSampleIntervalMs = value, config => config.PerfSampleIntervalMs),
            Flag(PerfRecordInBackgroundInput, () => PerfRecordInBackground, value => PerfRecordInBackground = value, config => config.PerfRecordInBackground),
            Number(PerfBackgroundIntervalSecondsInput, () => PerfBackgroundIntervalSeconds, value => PerfBackgroundIntervalSeconds = value, config => config.PerfBackgroundIntervalSeconds),
            Number(PerfHistorySamplesInput, () => PerfHistorySamples, value => PerfHistorySamples = value, config => config.PerfHistorySamples),
            Number(PerfGraphMinutesInput, () => PerfGraphMinutes, value => PerfGraphMinutes = value, config => config.PerfGraphMinutes),
            Flag(PerfCpuDisplayInput, () => PerfCpuDisplayIndex == 1, value => PerfCpuDisplayIndex = value ? 1 : 0, config => config.PerfCpuSingleCore),
            Number(PerfExportMinutesInput, () => PerfExportMinutes, value => PerfExportMinutes = value, config => config.PerfExportMinutes),
            Number(PerfUnattributedReadThresholdMiBInput, () => PerfUnattributedReadThresholdMiB, value => PerfUnattributedReadThresholdMiB = value, config => config.PerfUnattributedReadThresholdMiB),
            Number(PerfUnattributedReadMinutesInput, () => PerfUnattributedReadMinutes, value => PerfUnattributedReadMinutes = value, config => config.PerfUnattributedReadMinutes),
            Text(DownloadPathInput, () => DownloadPath, value => DownloadPath = value, config => config.DownloadPath),
            Text(ExportFilenameTemplateInput, () => ExportFilenameTemplate, value => ExportFilenameTemplate = value, config => config.ExportFilenameTemplate),
    }
        .Concat(InterfaceDefaults())
        .Concat(ReaderDefaults())
        .Concat(ViewerDefaults())
        .Concat(TaggingDefaults())
        .Concat(TagQueueDefaults())
        .Concat(FolderSourceDefaults())
        .Concat(LimitsDefaults())
        .Concat(QuickTagDefaults())
        .Concat(StatisticsDefaults())
        .Concat(BooruListDefaults())
        .Concat(BoardSuggestionDefaults())
        .Concat(CatalogLimitDefaults())
        .ToDictionary(setting => setting.Input, StringComparer.Ordinal);

    private IEnumerable<DefaultSetting> InterfaceDefaults()
    {
        yield return new(LanguageInput.Name!,
            config => string.Equals(SelectedLanguage?.Code, config.Language, StringComparison.OrdinalIgnoreCase),
            config => SelectedLanguage = LanguageChoices.FirstOrDefault(item => string.Equals(item.Code, config.Language, StringComparison.OrdinalIgnoreCase)) ?? SelectedLanguage,
            config => LanguageChoices.FirstOrDefault(item => string.Equals(item.Code, config.Language, StringComparison.OrdinalIgnoreCase))?.NativeName ?? config.Language);
        yield return Flag(ShowBooruActionsInput, () => ShowBooruActions, value => ShowBooruActions = value, config => config.ShowBooruTools);
        yield return Flag(UseSystemAccentInput, () => UseSystemAccent, value => UseSystemAccent = value, config => config.UseSystemAccent);
        yield return Flag(UseSystemFontInput, () => UseSystemFont, value => UseSystemFont = value, config => config.UseSystemFont);
        yield return Flag(ShrinkWindowForBarebonesInput, () => ShrinkWindowForBarebones, value => ShrinkWindowForBarebones = value, config => config.ShrinkWindowForBarebones);
        yield return Flag(ElevationAndFocusGlowInput, () => ElevationAndFocusGlow, value => ElevationAndFocusGlow = value, config => config.ElevationAndFocusGlow);
        yield return new(HeaderTaglineFixedIdInput.Name!,
            config => string.Equals(SelectedHeaderTaglineFixed?.Value, ResolveHeaderTaglineFixedChoice(config.HeaderTaglineFixedId)?.Value, StringComparison.Ordinal),
            config => SelectedHeaderTaglineFixed = ResolveHeaderTaglineFixedChoice(config.HeaderTaglineFixedId) ?? SelectedHeaderTaglineFixed,
            config => ResolveHeaderTaglineFixedChoice(config.HeaderTaglineFixedId)?.Label ?? string.Empty);
        yield return Flag(StatsHeaderMonitorInput, () => StatsHeaderMonitorShown, value => StatsHeaderMonitorShown = value, config => !IoStatsDisplay.HeaderIsOff(config.StatsHeaderGraph));
        yield return Choice(ViewerBackdropModeInput, () => SelectedViewerBackdropMode?.Value,
            value => SelectedViewerBackdropMode = Choice(ViewerBackdropModeChoices, value) ?? SelectedViewerBackdropMode,
            config => config.ViewerBackdropMode);
        yield return new(ViewerBackdropIntensityPercentInput.Name!,
            config => Math.Abs(ViewerBackdropIntensityPercent - config.ViewerBackdropIntensityPercent) < 1e-9
                && Math.Abs(ViewerBackdropIntensityPercentInput.Value - config.ViewerBackdropIntensityPercent) < 1e-9,
            config =>
            {
                ViewerBackdropIntensityPercent = config.ViewerBackdropIntensityPercent;
                ViewerBackdropIntensityPercentInput.Value = config.ViewerBackdropIntensityPercent;
            }, config => config.ViewerBackdropIntensityPercent.ToString(Texts.Culture));
        yield return Flag(DisableEffectsOnBatteryOrRdpInput, () => DisableEffectsOnBatteryOrRdp,
            value => DisableEffectsOnBatteryOrRdp = value, config => config.DisableEffectsOnBatteryOrRdp);
        yield return Choice(AccentColorModeInput, () => SelectedAccentColorMode?.Value,
            value => SelectedAccentColorMode = Choice(AccentColorModeChoices, value) ?? SelectedAccentColorMode, config => config.AccentColorMode);
        yield return Number(MediaAccentTransitionMsInput, () => MediaAccentTransitionMs, value => MediaAccentTransitionMs = value, config => config.MediaAccentTransitionMs);
        yield return Number(MediaAccentCacheEntriesInput, () => MediaAccentCacheEntries, value => MediaAccentCacheEntries = value, config => config.MediaAccentCacheEntries);
        yield return Choice(MascotModeInput, () => SelectedMascotMode?.Value,
            value => SelectedMascotMode = Choice(MascotModeChoices, value) ?? SelectedMascotMode,
            config => config.MascotMode);
        yield return Text(MascotLicenseInput, () => MascotLicense, value => MascotLicense = value, config => config.MascotLicense);
    }

    private IEnumerable<DefaultSetting> ReaderDefaults()
    {
        yield return Number(ReaderThumbnailWidthInput, () => ReaderThumbnailWidth, value => ReaderThumbnailWidth = value, config => config.ReaderThumbnailWidth);
        yield return Number(ReaderOpeningMediaWidthInput, () => ReaderOpeningMediaWidth, value => ReaderOpeningMediaWidth = value, config => config.ReaderOpeningMediaWidth);
        yield return Number(ArchiveThreadPreviewSizeInput, () => ArchiveThreadPreviewSize, value => ArchiveThreadPreviewSize = value, config => config.ArchiveThreadPreviewSize);
        yield return Choice(ReaderDateStyleInput, () => SelectedReaderDateStyle?.Value,
            value => SelectedReaderDateStyle = Choice(ReaderDateStyleChoices, value) ?? SelectedReaderDateStyle, config => config.ReaderDateStyle);
        yield return Choice(ReaderSpoilersInput, () => SelectedReaderSpoilers?.Value,
            value => SelectedReaderSpoilers = Choice(ReaderSpoilersChoices, value) ?? SelectedReaderSpoilers, config => config.ReaderSpoilers);
        yield return Number(ReaderFoldLinesInput, () => ReaderFoldLines, value => ReaderFoldLines = value, config => config.ReaderFoldLines);
        yield return Number(ReaderPreviewLinesInput, () => ReaderPreviewLines, value => ReaderPreviewLines = value, config => config.ReaderPreviewLines);
        yield return Number(ReaderPreviewDelayMsInput, () => ReaderPreviewDelayMs, value => ReaderPreviewDelayMs = value, config => config.ReaderPreviewDelayMs);
        yield return Number(ReaderReplyStepInput, () => ReaderReplyStep, value => ReaderReplyStep = value, config => config.ReaderReplyStep);
        yield return Number(ReaderReplyLinesInput, () => ReaderReplyLines, value => ReaderReplyLines = value, config => config.ReaderReplyLines);
        yield return Number(ReaderThreadingDepthInput, () => ReaderThreadingDepth, value => ReaderThreadingDepth = value, config => config.ReaderThreadingDepth);
        yield return Flag(ReaderTextlessLargeImagesInput, () => ReaderTextlessLargeImages, value => ReaderTextlessLargeImages = value, config => config.ReaderTextlessLargeImages);
        yield return Number(ReaderTextlessMediaWidthInput, () => ReaderTextlessMediaWidth, value => ReaderTextlessMediaWidth = value, config => config.ReaderTextlessMediaWidth);
        yield return Flag(ReaderFocusedMediaEnlargeInput, () => ReaderFocusedMediaEnlarge, value => ReaderFocusedMediaEnlarge = value, config => config.ReaderFocusedMediaEnlarge);
        yield return Number(ReaderFocusedMediaScalePercentInput, () => ReaderFocusedMediaScalePercent, value => ReaderFocusedMediaScalePercent = value, config => config.ReaderFocusedMediaScalePercent);
        yield return Flag(LocalMediaPreviewPrivacyEnabledInput, () => LocalMediaPreviewPrivacyEnabled, value => LocalMediaPreviewPrivacyEnabled = value, config => config.LocalMediaPreviewPrivacyEnabled);
        yield return Flag(LocalMediaPreviewPrivacyDownloadsInput, () => LocalMediaPreviewPrivacyDownloads, value => LocalMediaPreviewPrivacyDownloads = value, config => config.LocalMediaPreviewPrivacyDownloads);
        yield return Flag(LocalMediaPreviewPrivacyArchiveInput, () => LocalMediaPreviewPrivacyArchive, value => LocalMediaPreviewPrivacyArchive = value, config => config.LocalMediaPreviewPrivacyArchive);
        yield return Flag(LocalMediaPreviewPrivacyMediaInput, () => LocalMediaPreviewPrivacyMedia, value => LocalMediaPreviewPrivacyMedia = value, config => config.LocalMediaPreviewPrivacyMedia);
        yield return Flag(LocalMediaPreviewPrivacyTaggingInput, () => LocalMediaPreviewPrivacyTagging, value => LocalMediaPreviewPrivacyTagging = value, config => config.LocalMediaPreviewPrivacyTagging);
        yield return Flag(LocalMediaPreviewPrivacyFilmstripInput, () => LocalMediaPreviewPrivacyFilmstrip, value => LocalMediaPreviewPrivacyFilmstrip = value, config => config.LocalMediaPreviewPrivacyFilmstrip);
        yield return Flag(ReaderHoverEnlargeInput, () => ReaderHoverEnlarge, value => ReaderHoverEnlarge = value, config => config.ReaderHoverEnlarge);
        yield return Number(ReaderHoverEnlargeSizeInput, () => ReaderHoverEnlargeSize, value => ReaderHoverEnlargeSize = value, config => config.ReaderHoverEnlargeSize);
        yield return Number(ReaderHoverEnlargeDelayMsInput, () => ReaderHoverEnlargeDelayMs, value => ReaderHoverEnlargeDelayMs = value, config => config.ReaderHoverEnlargeDelayMs);
        yield return Flag(ReaderHoverVideoAutoplayInput, () => ReaderHoverVideoAutoplay,
            value => ReaderHoverVideoAutoplay = value, config => config.ReaderHoverVideoAutoplay);
        yield return Choice(ReaderHoverVideoIntervalModeInput, () => SelectedReaderHoverVideoIntervalMode?.Value,
            value => SelectedReaderHoverVideoIntervalMode = Choice(ReaderHoverVideoIntervalModeChoices, value) ?? SelectedReaderHoverVideoIntervalMode,
            config => config.ReaderHoverVideoIntervalMode);
        yield return Number(ReaderHoverVideoDelayMsInput, () => ReaderHoverVideoDelayMs,
            value => ReaderHoverVideoDelayMs = value, config => config.ReaderHoverVideoDelayMs);
        yield return Number(ReaderHoverVideoMaxFileMiBInput, () => ReaderHoverVideoMaxFileMiB,
            value => ReaderHoverVideoMaxFileMiB = value, config => config.ReaderHoverVideoMaxFileMiB);
        yield return Number(ReaderHoverVideoMaxMegapixelsInput, () => ReaderHoverVideoMaxMegapixels,
            value => ReaderHoverVideoMaxMegapixels = value, config => config.ReaderHoverVideoMaxMegapixels);
        yield return Number(ReaderHoverVideoIntervalInput, () => ReaderHoverVideoInterval,
            value => ReaderHoverVideoInterval = value, config => config.ReaderHoverVideoInterval);
        yield return Flag(ReaderMediaSidebarInput, () => ReaderMediaSidebar, value => ReaderMediaSidebar = value, config => config.ReaderMediaSidebar);
        yield return Choice(MediaControlsInput, () => SelectedMediaControls?.Value,
            value => SelectedMediaControls = Choice(MediaControlsChoices, value) ?? SelectedMediaControls, config => config.MediaControls);
        yield return Flag(MediaSidebarAutoHideInput, () => MediaSidebarAutoHide, value => MediaSidebarAutoHide = value, config => config.MediaSidebarAutoHide);
        yield return Number(MediaControlsHideMsInput, () => MediaControlsHideMs, value => MediaControlsHideMs = value, config => config.MediaControlsHideMs);
        yield return Choice(ReaderMediaSidebarScopeInput, () => SelectedReaderMediaSidebarScope?.Value,
            value => SelectedReaderMediaSidebarScope = Choice(ReaderMediaSidebarScopeChoices, value) ?? SelectedReaderMediaSidebarScope, config => config.ReaderMediaSidebarScope);
        yield return Choice(ReaderMediaSidebarSideInput, () => SelectedReaderMediaSidebarSide?.Value,
            value => SelectedReaderMediaSidebarSide = Choice(ReaderMediaSidebarSideChoices, value) ?? SelectedReaderMediaSidebarSide, config => config.ReaderMediaSidebarSide);
        yield return Number(ReaderMediaSidebarWidthInput, () => ReaderMediaSidebarWidth, value => ReaderMediaSidebarWidth = value, config => config.ReaderMediaSidebarWidth);
        yield return Number(ReaderMediaSidebarMinimumWidthInput, () => ReaderMediaSidebarMinimumWidth, value => ReaderMediaSidebarMinimumWidth = value, config => config.ReaderMediaSidebarMinimumWidth);
        yield return Number(ReaderContentMinimumWidthInput, () => ReaderContentMinimumWidth, value => ReaderContentMinimumWidth = value, config => config.ReaderContentMinimumWidth);
        yield return Choice(ReaderMediaClickInput, () => SelectedReaderMediaClick?.Value,
            value => SelectedReaderMediaClick = Choice(ReaderMediaClickChoices, value) ?? SelectedReaderMediaClick, config => ReaderMediaClickRules.ToKey(config.EffectiveReaderMediaClick));
        yield return Flag(ReaderInlineVideoAutoplayMutedInput, () => ReaderInlineVideoAutoplayMuted, value => ReaderInlineVideoAutoplayMuted = value, config => config.ReaderInlineVideoAutoplayMuted);
        yield return Flag(ReaderKeepImagesExpandedInput, () => ReaderKeepImagesExpanded, value => ReaderKeepImagesExpanded = value, config => config.ReaderKeepImagesExpanded);
        yield return Flag(ReaderSidebarVideoAutoplayInput, () => ReaderSidebarVideoAutoplay, value => ReaderSidebarVideoAutoplay = value, config => config.ReaderSidebarVideoAutoplay);
        yield return Flag(ReaderSidebarVideoLoopInput, () => ReaderSidebarVideoLoop, value => ReaderSidebarVideoLoop = value, config => config.ReaderSidebarVideoLoop);
        yield return Flag(ReaderSidebarVideoStartMutedInput, () => ReaderSidebarVideoStartMuted, value => ReaderSidebarVideoStartMuted = value, config => config.ReaderSidebarVideoStartMuted);
        yield return Flag(ReaderQuotePreviewAutoplayInput, () => ReaderQuotePreviewAutoplay, value => ReaderQuotePreviewAutoplay = value, config => config.ReaderQuotePreviewAutoplay);
        yield return Flag(ReaderQuotePreviewMutedInput, () => ReaderQuotePreviewMuted, value => ReaderQuotePreviewMuted = value, config => config.ReaderQuotePreviewMuted);
        yield return Number(ReaderInlineVideoMaxPlayersInput, () => ReaderInlineVideoMaxPlayers, value => ReaderInlineVideoMaxPlayers = value, config => config.ReaderInlineVideoMaxPlayers);
        yield return Number(ReaderInlineVideoMaxFileMiBInput, () => ReaderInlineVideoMaxFileMiB, value => ReaderInlineVideoMaxFileMiB = value, config => config.ReaderInlineVideoMaxFileMiB);
        yield return Number(ReaderMediaStripLimitInput, () => ReaderMediaStripLimit, value => ReaderMediaStripLimit = value, config => config.ReaderMediaStripLimit);
        yield return Flag(ReaderMediaGridInput, () => ReaderMediaGrid, value => ReaderMediaGrid = value, config => config.ReaderMediaGrid);
        yield return Number(ReaderMediaGridTextLimitInput, () => ReaderMediaGridTextLimit, value => ReaderMediaGridTextLimit = value, config => config.ReaderMediaGridTextLimit);
        yield return Number(ReaderPreviewPrefetchPostsInput, () => ReaderPreviewPrefetchPosts, value => ReaderPreviewPrefetchPosts = value, config => config.ReaderPreviewPrefetchPosts);
        yield return Number(ReaderPreviewSizeMemoryInput, () => ReaderPreviewSizeMemory, value => ReaderPreviewSizeMemory = value, config => config.ReaderPreviewSizeMemory);
        yield return Choice(GalleryFitUpscaleInput, () => SelectedGalleryFitUpscale?.Value,
            value => SelectedGalleryFitUpscale = Choice(GalleryFitUpscaleChoices, value) ?? SelectedGalleryFitUpscale, config => config.GalleryFitUpscaleLimited ? "Limited" : "Unlimited");
        yield return Number(GalleryFitMaxUpscalePercentInput, () => GalleryFitMaxUpscalePercent, value => GalleryFitMaxUpscalePercent = value, config => config.GalleryFitMaxUpscalePercent);
        yield return Number(GalleryMaxZoomPercentInput, () => GalleryMaxZoomPercent, value => GalleryMaxZoomPercent = value, config => config.GalleryMaxZoomPercent);
        yield return Number(ReadingHistoryLimitInput, () => ReadingHistoryLimit, value => ReadingHistoryLimit = value, config => config.ReadingHistoryLimit);
        yield return Number(ReadingHistoryMenuEntriesInput, () => ReadingHistoryMenuEntries, value => ReadingHistoryMenuEntries = value, config => config.ReadingHistoryMenuEntries);
    }

    private IEnumerable<DefaultSetting> ViewerDefaults()
    {
        yield return Choice(GalleryPlaybackModeInput, () => SelectedGalleryPlaybackMode?.Value,
            value => SelectedGalleryPlaybackMode = Choice(GalleryPlaybackModeChoices, value) ?? SelectedGalleryPlaybackMode, config => GalleryPlaybackPreferences.FromConfig(config).Mode.ToString());
        yield return Choice(GallerySlideshowVideoRuleInput, () => SelectedGallerySlideshowVideoRule?.Value,
            value => SelectedGallerySlideshowVideoRule = Choice(GallerySlideshowVideoRuleChoices, value) ?? SelectedGallerySlideshowVideoRule, config => GalleryPlaybackPreferences.FromConfig(config).VideoRule.ToString());
        yield return Number(GallerySlideshowVideoSecondsInput, () => GallerySlideshowVideoSeconds, value => GallerySlideshowVideoSeconds = value, config => GalleryPlaybackPreferences.FromConfig(config).VideoSeconds);
        yield return Number(GallerySlideshowVideoRepeatsInput, () => GallerySlideshowVideoRepeats, value => GallerySlideshowVideoRepeats = value, config => GalleryPlaybackPreferences.FromConfig(config).VideoRepeats);
        yield return Flag(GalleryVideoRepeatInput, () => GalleryVideoRepeat, value => GalleryVideoRepeat = value, config => GalleryPlaybackPreferences.FromConfig(config).VideoRepeat);
        yield return Flag(GalleryKeepVideoSpeedInput, () => GalleryKeepVideoSpeed, value => GalleryKeepVideoSpeed = value, config => GalleryPlaybackPreferences.FromConfig(config).KeepVideoSpeed);
        yield return Number(GalleryVideoSeekStepSecondsInput, () => GalleryVideoSeekStepSeconds, value => GalleryVideoSeekStepSeconds = value, config => config.GalleryVideoSeekStepSeconds);
        yield return Text(GalleryFrameDirectoryInput, () => GalleryFrameDirectory,
            value => { GalleryFrameDirectory = value; ClearGalleryFrameDirectoryError(); }, config => config.GalleryFrameDirectory);
        yield return Number(GalleryVideoSeekShortSecondsInput, () => GalleryVideoSeekShortSeconds, value => GalleryVideoSeekShortSeconds = value, config => config.GalleryVideoSeekShortSeconds);
        yield return Number(GalleryVideoSeekFarSecondsInput, () => GalleryVideoSeekFarSeconds, value => GalleryVideoSeekFarSeconds = value, config => config.GalleryVideoSeekFarSeconds);
        yield return Number(GalleryVideoVolumeWheelStepInput, () => GalleryVideoVolumeWheelStep, value => GalleryVideoVolumeWheelStep = value, config => config.GalleryVideoVolumeWheelStep);
        yield return Flag(GalleryMediaFocusInput, () => GalleryMediaFocus, value => GalleryMediaFocus = value, config => GalleryPlaybackPreferences.FromConfig(config).MediaFocus);
        yield return Flag(GalleryOverlayControlsInput, () => GalleryOverlayControls, value => GalleryOverlayControls = value, config => GalleryPlaybackPreferences.FromConfig(config).OverlayControls);
        yield return Flag(GalleryOverlayPostContextInput, () => GalleryOverlayPostContext, value => GalleryOverlayPostContext = value, config => GalleryPlaybackPreferences.FromConfig(config).OverlayPostContext);
        yield return Number(ControlsIdleHideMsInput, () => ControlsIdleHideMs, value => ControlsIdleHideMs = value, config => config.ControlsIdleHideMs);
        yield return Flag(GalleryFilmstripInput, () => GalleryFilmstrip, value => GalleryFilmstrip = value, config => config.GalleryFilmstrip);
        yield return Number(GalleryFilmstripHeightInput, () => GalleryFilmstripHeight, value => GalleryFilmstripHeight = value, config => config.GalleryFilmstripHeight);
        yield return Number(GalleryFilmstripPreloadInput, () => GalleryFilmstripPreload, value => GalleryFilmstripPreload = value, config => config.GalleryFilmstripPreload);
        yield return Number(MediaBadgeCollapseBelowInput, () => MediaBadgeCollapseBelow, value => MediaBadgeCollapseBelow = value, config => config.MediaBadgeCollapseBelow);
        yield return Number(MediaBadgeHideBelowInput, () => MediaBadgeHideBelow, value => MediaBadgeHideBelow = value, config => config.MediaBadgeHideBelow);
        yield return Number(MediaBadgeMaxPerCornerInput, () => MediaBadgeMaxPerCorner, value => MediaBadgeMaxPerCorner = value, config => config.MediaBadgeMaxPerCorner);
        yield return Number(GalleryStatusDwellMsInput, () => GalleryStatusDwellMs, value => GalleryStatusDwellMs = value, config => config.GalleryStatusDwellMs);
        yield return Number(MediaUnavailableDelayMsInput, () => MediaUnavailableDelayMs, value => MediaUnavailableDelayMs = value, config => config.MediaUnavailableDelayMs);
        yield return Number(GalleryPostTagChipLimitInput, () => GalleryPostTagChipLimit, value => GalleryPostTagChipLimit = value, config => config.GalleryPostTagChipLimit);
        yield return Number(GalleryThreadDockHeightInput, () => GalleryThreadDockHeight, value => GalleryThreadDockHeight = value, config => config.GalleryThreadDockHeight);
        yield return Number(GalleryFilmstripTileGapInput, () => GalleryFilmstripTileGap, value => GalleryFilmstripTileGap = value, config => config.GalleryFilmstripTileGap);
        if (_videoAutoplayInput != null)
            yield return Flag(_videoAutoplayInput, () => VideoAutoplay, value => VideoAutoplay = value, config => config.VideoAutoplay);
        yield return Flag(VideoStartMutedInput, () => VideoStartMuted, value => VideoStartMuted = value, config => config.VideoStartMuted);
        yield return Number(VideoVolumeInput, () => VideoVolume, value => VideoVolume = decimal.ToInt32(value!.Value), config => config.VideoVolume);
    }

    private IEnumerable<DefaultSetting> TaggingDefaults()
    {
        yield return Number(TagStampSizeInput, () => TagStampSize, value => TagStampSize = value, config => config.TagStampSize);
        yield return Number(TagQueueWalkWindowInput, () => TagQueueWalkWindow, value => TagQueueWalkWindow = value, config => config.TagQueueWalkWindow);
        yield return Number(TagQueueUndoDepthInput, () => TagQueueUndoDepth, value => TagQueueUndoDepth = value, config => config.TagQueueUndoDepth);
        yield return Number(TaggingCardCountInput, () => TaggingCardCount, value => TaggingCardCount = value, config => config.TaggingCardCount);
        yield return Flag(TaggingCardsDefaultInput, () => TaggingCardsDefault, value => TaggingCardsDefault = value, config => config.TaggingCardsDefault);
        yield return Choice(TaggingCard1Input, () => SelectedTaggingCard1?.Value,
            value => SelectedTaggingCard1 = Choice(TaggingCardChoices, value) ?? SelectedTaggingCard1, config => TaggingSettings.CardSlotIds(config)[0]);
        yield return Choice(TaggingCard2Input, () => SelectedTaggingCard2?.Value,
            value => SelectedTaggingCard2 = Choice(TaggingCardChoices, value) ?? SelectedTaggingCard2, config => TaggingSettings.CardSlotIds(config)[1]);
        yield return Choice(TaggingCard3Input, () => SelectedTaggingCard3?.Value,
            value => SelectedTaggingCard3 = Choice(TaggingCardChoices, value) ?? SelectedTaggingCard3, config => TaggingSettings.CardSlotIds(config)[2]);
        yield return Choice(TaggingCard4Input, () => SelectedTaggingCard4?.Value,
            value => SelectedTaggingCard4 = Choice(TaggingCardChoices, value) ?? SelectedTaggingCard4, config => TaggingSettings.CardSlotIds(config)[3]);
        yield return Choice(TaggingCard5Input, () => SelectedTaggingCard5?.Value,
            value => SelectedTaggingCard5 = Choice(TaggingCardChoices, value) ?? SelectedTaggingCard5, config => TaggingSettings.CardSlotIds(config)[4]);
    }

    private IEnumerable<DefaultSetting> TagQueueDefaults()
    {
        yield return Number(BooruRetryAfterCooldownHoursInput, () => BooruRetryAfterCooldownHours, value => BooruRetryAfterCooldownHours = value, config => config.BooruRetryAfterCooldownHours);
        yield return Number(ProfileRegistryLimitInput, () => ProfileRegistryLimit, value => ProfileRegistryLimit = value, config => config.ProfileRegistryLimit);
        yield return Number(PostFilterRuleLimitInput, () => PostFilterRuleLimit, value => PostFilterRuleLimit = value, config => config.PostFilterRuleLimit);
        yield return Number(HiddenPostLimitInput, () => HiddenPostLimit, value => HiddenPostLimit = value, config => config.HiddenPostLimit);
        yield return Number(TagQueueLimitInput, () => TagQueueLimit, value => TagQueueLimit = value, config => config.TagQueueLimit);
        yield return Number(TagQueueFileLimitMiBInput, () => TagQueueFileLimitMiB, value => TagQueueFileLimitMiB = value, config => config.TagQueueFileLimitMiB);
        yield return Number(TagQueueHistoryInput, () => TagQueueHistory, value => TagQueueHistory = value, config => config.TagQueueHistory);
        yield return Number(TagQueueGroupLimitInput, () => TagQueueGroupLimit, value => TagQueueGroupLimit = value, config => config.TagQueueGroupLimit);
        yield return Number(TagQueueGroupNameLimitInput, () => TagQueueGroupNameLimit, value => TagQueueGroupNameLimit = value, config => config.TagQueueGroupNameLimit);
        yield return Number(TagQueueConfirmAboveInput, () => TagQueueConfirmAbove, value => TagQueueConfirmAbove = value, config => config.TagQueueConfirmAbove);
        yield return Number(MediaTagListTopInput, () => MediaTagListTop, value => MediaTagListTop = value, config => config.MediaTagListTop);
        yield return Number(BooruResultTagsShownInput, () => BooruResultTagsShown, value => BooruResultTagsShown = value, config => config.BooruResultTagsShown);
        yield return Number(MediaTagListWidthInput, () => MediaTagListWidth, value => MediaTagListWidth = value, config => MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode).TagListWidth);
        yield return Number(MediaTagListHeightInput, () => MediaTagListHeight, value => MediaTagListHeight = value, config => MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode).TagListHeight);
        yield return Number(MediaPanelWidthInput, () => MediaPanelWidth, value => MediaPanelWidth = value, config => MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode).PanelWidth);
        yield return Number(MediaTileGapInput, () => MediaTileGap, value => MediaTileGap = value, config => MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode).TileGap);
        yield return Number(MediaPanelMinimumPageWidthInput, () => MediaPanelMinimumPageWidth, value => MediaPanelMinimumPageWidth = value, config => config.MediaPanelMinimumPageWidth);
    }

    private IEnumerable<DefaultSetting> FolderSourceDefaults()
    {
        yield return Number(FolderSourceMaxFilesInput, () => FolderSourceMaxFiles, value => FolderSourceMaxFiles = value, config => config.FolderSourceMaxFiles);
        yield return Number(FolderSourceMaxRootsInput, () => FolderSourceMaxRoots, value => FolderSourceMaxRoots = value, config => config.FolderSourceMaxRoots);
        yield return Number(FolderSourceHashParallelismInput, () => FolderSourceHashParallelism, value => FolderSourceHashParallelism = value, config => config.FolderSourceHashParallelism);
        yield return Number(FolderSourceHashMaxFileGiBInput, () => FolderSourceHashMaxFileGiB, value => FolderSourceHashMaxFileGiB = value, config => config.FolderSourceHashMaxFileGiB);
        yield return Flag(FolderSourceBackgroundHashingInput, () => FolderSourceBackgroundHashing, value => FolderSourceBackgroundHashing = value, config => config.FolderSourceBackgroundHashing);
        yield return Number(FolderSourceRescanMinutesInput, () => FolderSourceRescanMinutes, value => FolderSourceRescanMinutes = value, config => config.FolderSourceRescanMinutes);
        yield return Number(FolderSourceCatalogLimitMiBInput, () => FolderSourceCatalogLimitMiB, value => FolderSourceCatalogLimitMiB = value, config => config.FolderSourceCatalogLimitMiB);
        yield return Number(FolderSourceGalleryHashWindowInput, () => FolderSourceGalleryHashWindow, value => FolderSourceGalleryHashWindow = value, config => config.FolderSourceGalleryHashWindow);
    }

    private IEnumerable<DefaultSetting> LimitsDefaults()
    {
        yield return Number(ArchiveTagFilterTagsPerListInput, () => ArchiveTagFilterTagsPerList, value => ArchiveTagFilterTagsPerList = value, config => config.ArchiveTagFilterTagsPerList);
        yield return Number(UrlTextExportLimitMiBInput, () => UrlTextExportLimitMiB, value => UrlTextExportLimitMiB = value, config => config.UrlTextExportLimitMiB);
        yield return Number(ExportHistorySizeMiBInput, () => ExportHistorySizeMiB, value => ExportHistorySizeMiB = value, config => config.ExportHistorySizeMiB);
        yield return Number(ExportHistoryEntryLimitInput, () => ExportHistoryEntryLimit, value => ExportHistoryEntryLimit = value, config => config.ExportHistoryEntryLimit);
        yield return Number(BoardAdmissionSizeMiBInput, () => BoardAdmissionSizeMiB, value => BoardAdmissionSizeMiB = value, config => config.BoardAdmissionSizeMiB);
        yield return Number(SlashTagSuggestionCountInput, () => SlashTagSuggestionCount, value => SlashTagSuggestionCount = value, config => config.SlashTagSuggestionCount);
        yield return Number(VideoScrubCacheLimitMiBInput, () => VideoScrubCacheLimitMiB, value => VideoScrubCacheLimitMiB = value, config => config.VideoScrubCacheLimitMiB);
    }

    private IEnumerable<DefaultSetting> QuickTagDefaults()
    {
        yield return Number(QuickTagSuggestionCountInput, () => QuickTagSuggestionCount, value => QuickTagSuggestionCount = value, config => config.QuickTagSuggestionCount);
        yield return Number(QuickTagPanelSuggestionLimitInput, () => QuickTagPanelSuggestionLimit, value => QuickTagPanelSuggestionLimit = value, config => config.QuickTagPanelSuggestionLimit);
        yield return Number(QuickTagRecentCountInput, () => QuickTagRecentCount, value => QuickTagRecentCount = value, config => config.QuickTagRecentCount);
        yield return Number(QuickTagUndoDepthInput, () => QuickTagUndoDepth, value => QuickTagUndoDepth = value, config => config.QuickTagUndoDepth);
        yield return Number(QuickTagNeighbourScanInput, () => QuickTagNeighbourScan, value => QuickTagNeighbourScan = value, config => config.QuickTagNeighbourScan);
        yield return Number(QuickTagFilenameTokensInput, () => QuickTagFilenameTokens, value => QuickTagFilenameTokens = value, config => config.QuickTagFilenameTokens);
        yield return Number(QuickTagSourceTagsPerMediumInput, () => QuickTagSourceTagsPerMedium, value => QuickTagSourceTagsPerMedium = value, config => config.QuickTagSourceTagsPerMedium);
        yield return Number(QuickTagMarkedMediaLimitInput, () => QuickTagMarkedMediaLimit, value => QuickTagMarkedMediaLimit = value, config => config.QuickTagMarkedMediaLimit);
    }

    private IEnumerable<DefaultSetting> StatisticsDefaults()
    {
        yield return Flag(StatsHeaderIconsInput, () => StatsHeaderIcons, value => StatsHeaderIcons = value, config => config.StatsHeaderIcons);
        yield return Number(StatsSampleIntervalMsInput, () => StatsSampleIntervalMs, value => StatsSampleIntervalMs = value, config => config.StatsSampleIntervalMs);
        yield return Number(StatsHistorySamplesInput, () => StatsHistorySamples, value => StatsHistorySamples = value, config => config.StatsHistorySamples);
        yield return Flag(StatsTrayTooltipInput, () => StatsTrayTooltip, value => StatsTrayTooltip = value, config => config.StatsTrayTooltip);
        yield return Number(StatsBackgroundIntervalMsInput, () => StatsBackgroundIntervalMs, value => StatsBackgroundIntervalMs = value, config => config.StatsBackgroundIntervalMs);
        yield return Flag(StatsTrayMenuInput, () => StatsTrayMenu, value => StatsTrayMenu = value, config => config.StatsTrayMenu);
        yield return Flag(StatsPersistInput, () => StatsPersist, value => StatsPersist = value, config => config.StatsPersist);
        yield return Number(StatsRetentionDaysInput, () => StatsRetentionDays, value => StatsRetentionDays = value, config => config.StatsRetentionDays);
        yield return Number(StatsPersistIntervalMinutesInput, () => StatsPersistIntervalMinutes, value => StatsPersistIntervalMinutes = value, config => config.StatsPersistIntervalMinutes);
        yield return Number(StatsMaxSourcesInput, () => StatsMaxSources, value => StatsMaxSources = value, config => config.StatsMaxSources);
        yield return Number(StatsErrorHistoryEntriesInput, () => StatsErrorHistoryEntries, value => StatsErrorHistoryEntries = value, config => config.StatsErrorHistoryEntries);
    }

    /// <summary>The names of the inputs that can be reset (tests check that each one is an input of this page).</summary>
    internal IReadOnlyCollection<string> ResettableInputNames => DefaultSettings().Keys;

    private DefaultSetting Number(NumericUpDown input, Func<decimal?> current, Action<decimal?> set, Func<Config, decimal> defaultOf) =>
        new(input.Name!, config => !NumberDraftChanged(input, current(), defaultOf(config)) && !DataValidationErrors.GetHasErrors(input), config =>
        {
            decimal value = defaultOf(config);
            set(value);
            ResetNumber(input, value);
            ClearResetNumberError(input);
        }, config => defaultOf(config).ToString("G29", Texts.Culture));

    private static DefaultSetting Flag(Control input, Func<bool> current, Action<bool> set, Func<Config, bool> defaultOf) =>
        new(input.Name!, config => current() == defaultOf(config), config => set(defaultOf(config)),
            config => Texts.T(defaultOf(config) ? "settings.modified.on" : "settings.modified.off"));

    private static DefaultSetting Choice(Control input, Func<string?> current, Action<string> set, Func<Config, string> defaultOf) =>
        new(input.Name!, config => string.Equals(current(), defaultOf(config), StringComparison.Ordinal), config => set(defaultOf(config)),
            config => input is ComboBox box ? ChoiceDefault(box, defaultOf(config)) : defaultOf(config));

    private static DefaultSetting Text(Control input, Func<string?> current, Action<string> set, Func<Config, string> defaultOf) =>
        new(input.Name!, config => string.Equals(current(), defaultOf(config), StringComparison.Ordinal), config => set(defaultOf(config)), defaultOf);

    private static string ChoiceDefault(ComboBox input, string value) =>
        input.Items.OfType<SettingsChoice>().FirstOrDefault(choice => choice.Value == value)?.Label
        ?? input.Items.OfType<WindowMaterialChoice>().FirstOrDefault(choice => choice.Value == value)?.Content as string
        ?? value;

    private static string IndexedDefault(ComboBox input, int index) =>
        index >= 0 && index < input.Items.Count ? input.Items[index]?.ToString() ?? string.Empty : string.Empty;
}
