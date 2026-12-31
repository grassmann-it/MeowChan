using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    internal DownloadDestinationValidator DestinationValidator { get; set; } = DownloadDestinationValidator.Shared;
    private long _draftRevision;
    private CancellationTokenSource? _destinationWait;
    private DownloadDestinationStatus? _destinationStatus;
    private bool _isCheckingDestination;
    public string CheckDestinationLabel => Texts.T("destination.check");
    public string CancelDestinationCheckLabel => Texts.T("destination.cancel");
    public string DestinationPolicyHint => Texts.T("destination.policy");
    public string DestinationScopeHint => Texts.T(HasDownloadStorage ? "downloadStorage.newOnlyHint" : "destination.scope");
    public string NormalizedDestination
    {
        get
        {
            DownloadDestinationResult result = DownloadDestinationValidator.Normalize(DownloadPath, _config.DownloadPathBaseDirectory);
            return result.NormalizedPath == null ? Texts.T("destination.noPreview")
                : Texts.T("destination.normalized", result.NormalizedPath);
        }
    }
    public bool ShowNormalizedDestinationPreview
    {
        get
        {
            DownloadDestinationResult result = DownloadDestinationValidator.Normalize(DownloadPath, _config.DownloadPathBaseDirectory);
            if (result.NormalizedPath == null) return true;
            string trimmed = DownloadPath?.Trim() ?? string.Empty;
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return !string.Equals(trimmed, result.NormalizedPath, comparison);
        }
    }
    public bool IsCheckingDestination => _isCheckingDestination;
    public bool HasDestinationStatus => _destinationStatus != null;
    public string DestinationStatusText => Texts.T("destination." + (_destinationStatus?.ToString() ?? "NotChecked"));

    private void NotifyDestinationPreviewChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NormalizedDestination)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowNormalizedDestinationPreview)));
    }

    private void NotifyDestinationStatusChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DestinationStatusText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasDestinationStatus)));
    }
    public string DestinationCleanupWarning => DownloadDestinationValidator.Shared.HasCleanupFailure ? Texts.T("destination.cleanupWarning", DownloadDestinationValidator.Shared.LastCleanupFailurePath ?? Texts.T("destination.unknownProbe")) : string.Empty;

    private void OnDestinationCleanupFailed() => Dispatcher.UIThread.Post(() =>
    {
        if (!_isClosed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DestinationCleanupWarning)));
    });

    private bool ValidateDestinationSyntax(out string? normalizedPath)
    {
        DownloadDestinationResult syntax = DownloadDestinationValidator.Normalize(DownloadPath, _config.DownloadPathBaseDirectory);
        normalizedPath = syntax.NormalizedPath;
        if (normalizedPath != null) return true;
        ShowDestinationError("settings.pathInvalid");
        return false;
    }

    private void ShowDestinationError(string key, params object?[] arguments)
    {
        SetDownloadPathError(key, arguments);
        _firstInvalidInput = DownloadPathInput;
        FinishFieldValidation();
    }

    private void SetDownloadPathError(string key, params object?[] arguments)
        => SetDownloadPathError(new LocalizedMessage(key, arguments));

    private void SetDownloadPathError(LocalizedMessage message)
    {
        string rendered = message.Render();
        DownloadPathInputError.Text = rendered;
        DownloadPathInputError.IsVisible = true;
        SetFieldErrorHelp(DownloadPathInput, message.Render);
    }

    private bool _downloadRootReselected;

    private bool DestinationPathChanged(string path)
    {
        string? previous = DownloadDestinationValidator.Normalize(_config.DownloadPath, _config.DownloadPathBaseDirectory).NormalizedPath;
        return previous == null || !string.Equals(System.IO.Path.TrimEndingDirectorySeparator(previous),
            System.IO.Path.TrimEndingDirectorySeparator(path),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private async Task<DownloadDestinationResult?> CheckDestinationAsync(string path, int reserveGiB)
    {
        long revision = _draftRevision;
        _destinationWait = new CancellationTokenSource();
        CancellationToken cancellation = _destinationWait.Token;
        _isCheckingDestination = true;
        try
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCheckingDestination)));
            DownloadDestinationResult result = await DestinationValidator.CheckAsync(path,
                _config.DownloadPathBaseDirectory, checked((long)reserveGiB * (1L << 30)), TimeSpan.FromSeconds(5), cancellation);
            if (_isClosed || !CanEditDraft || revision != _draftRevision) return null;
            _destinationStatus = result.Status;
            NotifyDestinationStatusChanged();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DestinationCleanupWarning)));
            if (!result.CanApply) ShowDestinationError("destination." + result.Status);
            return result;
        }
        finally
        {
            _destinationWait?.Dispose();
            _destinationWait = null;
            _isCheckingDestination = false;
            if (!_isClosed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCheckingDestination)));
        }
    }

    private async void OnCheckDestinationClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsBusy || !CanEditDraft || _isClosed) return;
        IsBusy = true;
        SetErrorMessage(null);
        SetStatusMessage(null);
        try
        {
            if (!ValidateDestinationSyntax(out string? path) || !ValidateNumericDraft()) return;
            await CheckDestinationAsync(path!, GetInteger(MinimumFreeSpaceGiB, ReserveLabel, Config.MinimumFreeSpaceGiBMinimum, Config.MinimumFreeSpaceGiBMaximum));
        }
        finally { IsBusy = false; }
    }

    private void OnCancelDestinationCheckClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => _destinationWait?.Cancel();

    private Control? _firstInvalidInput;
    private readonly Dictionary<string, Func<string>> _fieldHelpErrors = new();
    private string FieldHelp(string field, string baseline) => _fieldHelpErrors.TryGetValue(field, out Func<string>? error) ? error() : baseline;
    private static string NumberHint(string key, NumericUpDown input, decimal defaultValue) =>
        Texts.T(key, Texts.Number(defaultValue), Texts.Number(input.Minimum), Texts.Number(input.Maximum));

    private static string DefaultAndRange(decimal value, decimal minimum, decimal maximum, string? unit = null)
    {
        string Format(decimal number) => Texts.Number(number) + (unit == null ? string.Empty : " " + unit);
        return Texts.T("settings.booruList.default", Format(value)) + " · " + Texts.T("settings.reader.range", Format(minimum), Format(maximum));
    }

    public string DownloadPathHelp => FieldHelp(nameof(DownloadPathInput), PathHint);
    public string RecheckTimerHelp => FieldHelp(nameof(RecheckTimerInput), SecondsHelp + ". " + RecheckTimerHint);
    public string BandwidthInputHelp => FieldHelp(nameof(BandwidthInput), BandwidthHelp + ". " + BandwidthHint);
    public string ParallelDownloadsHelp => FieldHelp(nameof(ParallelDownloadsInput), Texts.T("settings.unitCount") + ". " + ParallelHint);
    public string ParallelDownloadsSafetyHelp => FieldHelp(nameof(ParallelDownloadsSafetyInput), Texts.T("settings.unitCount") + ". " + ParallelSafetyHint);
    public string ParallelDownloadsPerSourceHelp => FieldHelp(nameof(ParallelDownloadsPerSourceInput), Texts.T("settings.unitCount") + ". " + ParallelDownloadsPerSourceHint);
    public string ReserveInputHelp => FieldHelp(nameof(ReserveInput), Texts.T("settings.unitGiB") + ". " + ReserveHint);
    public string ProductionWorkersHelp => FieldHelp(nameof(ProductionWorkersInput), Texts.T("settings.unitCount") + ". " + ProductionWorkersHint);
    public string WorkerIdleMinutesHelp => FieldHelp(nameof(WorkerIdleMinutesInput), Texts.T("settings.unitMinutes") + ". " + WorkerIdleMinutesHint);
    public string SourceHeapMiBHelp => FieldHelp(nameof(SourceHeapMiBInput), Texts.T("settings.unitMiB") + ". " + SourceHeapMiBHint);
    public string FilterHeapMiBHelp => FieldHelp(nameof(FilterHeapMiBInput), Texts.T("settings.unitMiB") + ". " + FilterHeapMiBHint);
    public string BooruCatalogMiBHelp => FieldHelp(nameof(BooruCatalogMiBInput), Texts.T("settings.unitMiB") + ". " + BooruCatalogMiBHint);
    public string BooruRetryAfterCooldownHoursHelp => FieldHelp(nameof(BooruRetryAfterCooldownHoursInput), Texts.T("settings.unitHours") + ". " + BooruRetryAfterCooldownHoursHint);
    public string PrivateTagLimitHelp => FieldHelp(nameof(PrivateTagLimitInput), Texts.T("settings.unitCount") + ". " + PrivateTagLimitHint);
    public string PrivateTagFileMiBHelp => FieldHelp(nameof(PrivateTagFileMiBInput), Texts.T("settings.unitMiB") + ". " + PrivateTagFileMiBHint);
    public string PrivateTagCustomKindLimitHelp => FieldHelp(nameof(PrivateTagCustomKindLimitInput), PrivateTagCustomKindLimitHint);
    public string PrivateTagParentLimitHelp => FieldHelp(nameof(PrivateTagParentLimitInput), PrivateTagParentLimitHint);
    public string SavedMediaFilterLimitHelp => FieldHelp(nameof(SavedMediaFilterLimitInput), SavedMediaFilterLimitHint);
    public string MediaIndexCacheMiBHelp => FieldHelp(nameof(MediaIndexCacheMiBInput), Texts.T("settings.unitMiB") + ". " + MediaIndexCacheMiBHint);
    public string WriterManifestCacheMiBHelp => FieldHelp(nameof(WriterManifestCacheMiBInput), Texts.T("settings.unitMiB") + ". " + WriterManifestCacheMiBHint);
    public string JournalStartupCacheMiBHelp => FieldHelp(nameof(JournalStartupCacheMiBInput), Texts.T("settings.unitMiB") + ". " + JournalStartupCacheMiBHint);
    public string FavoriteEntryLimitHelp => FieldHelp(nameof(FavoriteEntryLimitInput), Texts.T("settings.unitCount") + ". " + FavoriteEntryLimitHint);
    public string FavoriteFileLimitMiBHelp => FieldHelp(nameof(FavoriteFileLimitMiBInput), Texts.T("settings.unitMiB") + ". " + FavoriteFileLimitMiBHint);
    public string PostBookmarkLimitHelp => FieldHelp(nameof(PostBookmarkLimitInput), Texts.T("settings.unitCount") + ". " + PostBookmarkLimitHint);
    public string SavedSearchLimitHelp => FieldHelp(nameof(SavedSearchLimitInput), Texts.T("settings.unitCount") + ". " + SavedSearchLimitHint);
    public string ReaderGroupLimitHelp => FieldHelp(nameof(ReaderGroupLimitInput), Texts.T("settings.unitCount") + ". " + ReaderGroupLimitHint);
    public string ProfileRegistryLimitHelp => FieldHelp(nameof(ProfileRegistryLimitInput), Texts.T("settings.unitCount") + ". " + ProfileRegistryLimitHint);
    public string SourcesWatchPreviewRowsHelp => FieldHelp(nameof(SourcesWatchPreviewRowsInput), Texts.T("settings.unitCount") + ". " + SourcesWatchPreviewRowsHint);
    public string ExportConfirmFilesHelp => FieldHelp(nameof(ExportConfirmFilesInput), Texts.T("settings.unitCount") + ". " + ExportConfirmFilesHint);
    public string ExportConfirmGiBHelp => FieldHelp(nameof(ExportConfirmGiBInput), Texts.T("settings.unitGiB") + ". " + ExportConfirmGiBHint);
    public string PosterCacheLimitMiBHelp => FieldHelp(nameof(PosterCacheLimitMiBInput), Texts.T("settings.unitMiB") + ". " + PosterCacheLimitMiBHint);
    public string PosterCacheFileLimitHelp => FieldHelp(nameof(PosterCacheFileLimitInput), Texts.T("settings.unitCount") + ". " + PosterCacheFileLimitHint);
    public string AudioProbeCacheLimitMiBHelp => FieldHelp(nameof(AudioProbeCacheLimitMiBInput), Texts.T("settings.unitMiB") + ". " + AudioProbeCacheLimitMiBHint);
    public string AudioProbeCacheEntriesHelp => FieldHelp(nameof(AudioProbeCacheEntriesInput), Texts.T("settings.unitCount") + ". " + AudioProbeCacheEntriesHint);
    public string ThumbnailCacheTilesHelp => FieldHelp(nameof(ThumbnailCacheTilesInput), Texts.T("settings.unitCount") + ". " + ThumbnailCacheTilesHint);
    public string ClipboardUrlLimitHelp => FieldHelp(nameof(ClipboardUrlLimitInput), Texts.T("settings.unitCount") + ". " + ClipboardUrlLimitHint);
    public string ClipboardTextLimitKiBHelp => FieldHelp(nameof(ClipboardTextLimitKiBInput), Texts.T("settings.unitKiB") + ". " + ClipboardTextLimitKiBHint);
    public string GalleryImageCacheMiBHelp => FieldHelp(nameof(GalleryImageCacheMiBInput), Texts.T("settings.unitMiB") + ". " + GalleryImageCacheMiBHint);
    public string GalleryPreloadAheadHelp => FieldHelp(nameof(GalleryPreloadAheadInput), Texts.T("settings.unitCount") + ". " + GalleryPreloadAheadHint);
    public string GalleryPreloadBehindHelp => FieldHelp(nameof(GalleryPreloadBehindInput), Texts.T("settings.unitCount") + ". " + GalleryPreloadBehindHint);
    public string ImageTileDiskCacheMiBHelp => FieldHelp(nameof(ImageTileDiskCacheMiBInput), Texts.T("settings.unitMiB") + ". " + ImageTileDiskCacheMiBHint);
    public string PixelBufferReleaseSecondsHelp => FieldHelp(nameof(PixelBufferReleaseSecondsInput), Texts.T("settings.unitSeconds") + ". " + PixelBufferReleaseSecondsHint);
    public string ImportMaxFilesPerBatchHelp => FieldHelp(nameof(ImportMaxFilesPerBatchInput), Texts.T("settings.unitCount") + ". " + ImportMaxFilesPerBatchHint);
    public string ImportMaxBatchGiBHelp => FieldHelp(nameof(ImportMaxBatchGiBInput), Texts.T("settings.unitGiB") + ". " + ImportMaxBatchGiBHint);
    public string ImportMaxFileMiBHelp => FieldHelp(nameof(ImportMaxFileMiBInput), Texts.T("settings.unitMiB") + ". " + ImportMaxFileMiBHint);
    public string ImportMaxTotalFilesHelp => FieldHelp(nameof(ImportMaxTotalFilesInput), Texts.T("settings.unitCount") + ". " + ImportMaxTotalFilesHint);
    public string ImportMaxTagsPerBatchHelp => FieldHelp(nameof(ImportMaxTagsPerBatchInput), Texts.T("settings.unitCount") + ". " + ImportMaxTagsPerBatchHint);
    public string ImportMaxBatchesHelp => FieldHelp(nameof(ImportMaxBatchesInput), Texts.T("settings.unitCount") + ". " + ImportMaxBatchesHint);
    public string MediaIndexMaxEntriesHelp => FieldHelp(nameof(MediaIndexMaxEntriesInput), Texts.T("settings.unitCount") + ". " + MediaIndexMaxEntriesHint);
    public string MediaIndexMaxThreadsHelp => FieldHelp(nameof(MediaIndexMaxThreadsInput), Texts.T("settings.unitCount") + ". " + MediaIndexMaxThreadsHint);
    public string ImportCatalogLimitMiBHelp => FieldHelp(nameof(ImportCatalogLimitMiBInput), Texts.T("settings.unitMiB") + ". " + ImportCatalogLimitMiBHint);

    private void NotifyFieldHelpChanged()
    {
        // One refresh of the modified marks for all of these notifications instead of one each.
        using IDisposable? batch = _refreshingLanguageLabels ? null : BeginModifiedRefreshBatch();
        foreach (string property in new[] { nameof(DownloadPathHelp), nameof(RecheckTimerHelp), nameof(BandwidthInputHelp),
            nameof(CompletedMediaVerificationHoursHelp), nameof(CompletedMediaVerificationsPerMinuteHelp), nameof(MediaVerificationHistoryLimitHelp),
            nameof(ParallelDownloadsHelp), nameof(ParallelDownloadsSafetyHelp), nameof(ReserveInputHelp), nameof(ProductionWorkersHelp),
            nameof(ParallelDownloadsPerSourceHelp),
            nameof(WorkerIdleMinutesHelp), nameof(SourceHeapMiBHelp), nameof(FilterHeapMiBHelp), nameof(BooruCatalogMiBHelp),
            nameof(LocalTaggerManifestKiBHelp), nameof(LocalTaggerWeightsMiBHelp), nameof(LocalTaggerInputTensorMiBHelp),
            nameof(TagSuggestionConfidencePercentHelp), nameof(TagSuggestionStoreMiBHelp),
            nameof(BooruRetryAfterCooldownHoursHelp),
            nameof(UpdateIntervalHelp), nameof(UpdateRetryHelp),
            nameof(PrivateTagLimitHelp), nameof(PrivateTagFileMiBHelp), nameof(MediaIndexCacheMiBHelp), nameof(WriterManifestCacheMiBHelp), nameof(JournalStartupCacheMiBHelp),
            nameof(PrivateTagCustomKindLimitHelp),
            nameof(PrivateTagParentLimitHelp),
            nameof(SavedMediaFilterLimitHelp),
            nameof(ProfileRegistryLimitHelp),
            nameof(FavoriteEntryLimitHelp), nameof(FavoriteFileLimitMiBHelp), nameof(PostBookmarkLimitHelp), nameof(SavedSearchLimitHelp), nameof(ReaderGroupLimitHelp), nameof(SourcesWatchPreviewRowsHelp), nameof(ExportConfirmFilesHelp), nameof(ExportConfirmGiBHelp), nameof(PosterCacheLimitMiBHelp), nameof(PosterCacheFileLimitHelp), nameof(AudioProbeCacheLimitMiBHelp), nameof(AudioProbeCacheEntriesHelp), nameof(ThumbnailCacheTilesHelp), nameof(GalleryImageCacheMiBHelp), nameof(GalleryPreloadAheadHelp), nameof(GalleryPreloadBehindHelp), nameof(ImageTileDiskCacheMiBHelp), nameof(PixelBufferReleaseSecondsHelp), nameof(ClipboardUrlLimitHelp), nameof(ClipboardTextLimitKiBHelp), nameof(ImportMaxFilesPerBatchHelp), nameof(ImportMaxBatchGiBHelp), nameof(ImportMaxFileMiBHelp), nameof(ImportMaxTotalFilesHelp), nameof(ImportCatalogLimitMiBHelp), nameof(ImportMaxTagsPerBatchHelp), nameof(ImportMaxBatchesHelp), nameof(FolderSourceMaxFilesHelp), nameof(FolderSourceMaxRootsHelp), nameof(FolderSourceHashParallelismHelp), nameof(FolderSourceHashMaxFileGiBHelp), nameof(FolderSourceRescanMinutesHelp), nameof(FolderSourceCatalogLimitMiBHelp), nameof(FolderSourceGalleryHashWindowHelp), nameof(MediaIndexMaxEntriesHelp), nameof(MediaIndexMaxThreadsHelp) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        NotifyStatisticsHelpChanged();
        NotifyReaderHelpChanged();
        NotifyBooruSearchHelpChanged();
        NotifyYtDlpHelpChanged();
        NotifyTagQueueHelpChanged();
        NotifyBooruGalleryHelpChanged();
        UpdateBooruListHelp();
        NotifyViewerHelpChanged();
        NotifyQuickTagHelpChanged();
        NotifyLimitsHelpChanged();
        NotifyWorkViewNoticeHelpChanged();
        RaiseToastHelpChanged();
        NotifySystemNotificationsHelpChanged();
        NotifyReaderFindHelpChanged();
        NotifyReaderTagHelpChanged();
        NotifyShutdownLimitHelpChanged();
        NotifyBulkRetryHelpChanged();
        NotifyAdaptiveRecheckHelpChanged();
        NotifyViewerBackdropHelpChanged();
        NotifyAccentEffectsHelpChanged();
        Raise([nameof(SettingsContentMaxWidthHelp), nameof(UiTextPercentHelp), nameof(MotionDurationPercentHelp), nameof(ShapePercentHelp), nameof(DensityPercentHelp)]);
    }

    private void SetFieldErrorHelp(Control input, Func<string> message)
    {
        _fieldHelpErrors[input.Name!] = message;
        NotifyFieldHelpChanged();
    }
    private string? _errorDetails;
    public string ErrorDetailsLabel => Texts.T("settings.errorDetails");
    public string? ErrorDetails
    {
        get => _errorDetails;
        private set
        {
            SetField(ref _errorDetails, value, nameof(ErrorDetails));
            if (!_isClosed)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasErrorDetails)));
        }
    }
    public bool HasErrorDetails => !string.IsNullOrEmpty(ErrorDetails);

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> NumericFields()
    {
        foreach (var field in WorkViewNoticeNumericFields()) yield return field;
        foreach (var field in ToastNumericFields()) yield return field;
        foreach (var field in SystemNotificationNumericFields()) yield return field;
        foreach (var field in ReaderFindNumericFields()) yield return field;
        foreach (var field in ReaderTagNumericFields()) yield return field;
        foreach (var field in ShutdownLimitNumericFields()) yield return field;
        foreach (var field in BulkRetryNumericFields()) yield return field;
        foreach (var field in UpdateNumericFields()) yield return field;
        yield return (RecheckTimerInput, RecheckTimer, RecheckLabel, SecondsHelp, 10, 4294967, true);
        foreach (var field in AdaptiveRecheckNumericFields()) yield return field;
        foreach (var field in MediaVerificationNumericFields()) yield return field;
        yield return (BandwidthInput, BandwidthLimiterMB, BandwidthLabel, BandwidthHelp, Config.BandwidthLimiterMinimumMiB, Config.BandwidthLimiterMaximumMiB, false);
        yield return (ParallelDownloadsInput, MaxParallelDownloads, ParallelLabel, Texts.T("settings.unitCount"), Config.MaxParallelDownloadsMinimum, Config.MaxParallelDownloadsMaximum, true);
        yield return (ParallelDownloadsSafetyInput, ParallelDownloadsSafetyLimit, ParallelSafetyLabel, Texts.T("settings.unitCount"), 1, Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit, true);
        yield return (ParallelDownloadsPerSourceInput, ParallelDownloadsPerSource, ParallelDownloadsPerSourceLabel, Texts.T("settings.unitCount"), 1, Downloader.DownloadQueue.MaximumParallelDownloadsSafetyLimit, true);
        yield return (ReserveInput, MinimumFreeSpaceGiB, ReserveLabel, Texts.T("settings.unitGiB"), Config.MinimumFreeSpaceGiBMinimum, Config.MinimumFreeSpaceGiBMaximum, true);
        yield return (ProductionWorkersInput, ProductionWorkers, ProductionWorkersLabel, Texts.T("settings.unitCount"), 1, 8, true);
        yield return (WorkerIdleMinutesInput, WorkerIdleMinutes, WorkerIdleMinutesLabel, Texts.T("settings.unitMinutes"), 1, 30, true);
        yield return (SourceHeapMiBInput, SourceHeapMiB, SourceHeapMiBLabel, Texts.T("settings.unitMiB"), 128, 1024, true);
        yield return (FilterHeapMiBInput, FilterHeapMiB, FilterHeapMiBLabel, Texts.T("settings.unitMiB"), 256, 2048, true);
        yield return (TagSuggestionConfidencePercentInput, TagSuggestionConfidencePercent, TagSuggestionConfidencePercentLabel, "%",
            TagSuggestionConfidencePercentMinimum, TagSuggestionConfidencePercentMaximum, true);
        yield return (TagSuggestionStoreMiBInput, TagSuggestionStoreMiB, TagSuggestionStoreMiBLabel, Texts.T("settings.unitMiB"),
            TagSuggestionStoreMiBMinimum, TagSuggestionStoreMiBMaximum, true);
        yield return (LocalTaggerManifestKiBInput, LocalTaggerManifestKiB, LocalTaggerManifestKiBLabel, Texts.T("settings.unitKiB"),
            LocalTaggerManifestKiBMinimum, LocalTaggerManifestKiBMaximum, true);
        yield return (LocalTaggerWeightsMiBInput, LocalTaggerWeightsMiB, LocalTaggerWeightsMiBLabel, Texts.T("settings.unitMiB"),
            LocalTaggerWeightsMiBMinimum, LocalTaggerWeightsMiBMaximum, true);
        yield return (LocalTaggerInputTensorMiBInput, LocalTaggerInputTensorMiB, LocalTaggerInputTensorMiBLabel, Texts.T("settings.unitMiB"),
            LocalTaggerInputTensorMiBMinimum, LocalTaggerInputTensorMiBMaximum, true);
        yield return (BooruCatalogMiBInput, BooruCatalogMiB, BooruCatalogMiBLabel, Texts.T("settings.unitMiB"),
            Config.BooruCatalogMinimumLimitMiB, Config.BooruCatalogMaximumLimitMiB, true);
        yield return (BooruRetryAfterCooldownHoursInput, BooruRetryAfterCooldownHours, BooruRetryAfterCooldownHoursLabel, Texts.T("settings.unitHours"),
            Config.BooruRetryAfterCooldownMinimumHours, Config.BooruRetryAfterCooldownMaximumHours, true);
        yield return (PrivateTagLimitInput, PrivateTagLimit, PrivateTagLimitLabel, Texts.T("settings.unitCount"),
            Config.PrivateTagMinimumLimit, Config.PrivateTagMaximumLimit, true);
        yield return (PrivateTagFileMiBInput, PrivateTagFileMiB, PrivateTagFileMiBLabel, Texts.T("settings.unitMiB"),
            Config.PrivateTagFileMinimumLimitMiB, Config.PrivateTagFileMaximumLimitMiB, true);
        yield return (PrivateTagCustomKindLimitInput, PrivateTagCustomKindLimit, PrivateTagCustomKindLimitLabel, Texts.T("settings.unitCount"),
            Config.PrivateTagCustomKindMinimum, Config.PrivateTagCustomKindMaximum, true);
        yield return (PrivateTagParentLimitInput, PrivateTagParentLimit, PrivateTagParentLimitLabel, Texts.T("settings.unitCount"),
            Config.PrivateTagParentMinimum, Config.PrivateTagParentMaximum, true);
        yield return (SavedMediaFilterLimitInput, SavedMediaFilterLimit, SavedMediaFilterLimitLabel, Texts.T("settings.unitCount"),
            Config.SavedMediaFilterMinimum, Config.SavedMediaFilterMaximum, true);
        yield return (MediaIndexCacheMiBInput, MediaIndexCacheMiB, MediaIndexCacheMiBLabel, Texts.T("settings.unitMiB"),
            Config.MediaIndexCacheMinimumLimitMiB, Config.MediaIndexCacheMaximumLimitMiB, true);
        yield return (JournalStartupCacheMiBInput, JournalStartupCacheMiB, JournalStartupCacheMiBLabel, Texts.T("settings.unitMiB"),
            Persistence.WorkStateStore.JournalStartupCacheMinMiB, Persistence.WorkStateStore.JournalStartupCacheMaxMiB, true);
        yield return (FavoriteEntryLimitInput, FavoriteEntryLimit, FavoriteEntryLimitLabel, Texts.T("settings.unitCount"),
            Config.FavoriteEntryLimitMinimum, Config.FavoriteEntryLimitMaximum, true);
        yield return (FavoriteFileLimitMiBInput, FavoriteFileLimitMiB, FavoriteFileLimitMiBLabel, Texts.T("settings.unitMiB"),
            Config.FavoriteFileLimitMiBMinimum, Config.FavoriteFileLimitMiBMaximum, true);
        yield return (PostBookmarkLimitInput, PostBookmarkLimit, PostBookmarkLimitLabel, Texts.T("settings.unitCount"),
            Config.PostBookmarkLimitMinimum, Config.PostBookmarkLimitMaximum, true);
        yield return (SavedSearchLimitInput, SavedSearchLimit, SavedSearchLimitLabel, Texts.T("settings.unitCount"),
            Config.SavedSearchLimitMinimum, Config.SavedSearchLimitMaximum, true);
        yield return (ReaderGroupLimitInput, ReaderGroupLimit, ReaderGroupLimitLabel, Texts.T("settings.unitCount"),
            Config.ReaderGroupLimitMinimum, Config.ReaderGroupLimitMaximum, true);
        yield return (ProfileRegistryLimitInput, ProfileRegistryLimit, ProfileRegistryLimitLabel, Texts.T("settings.unitCount"),
            Config.ProfileRegistryLimitMinimum, Config.ProfileRegistryLimitMaximum, true);
        yield return (SourcesWatchPreviewRowsInput, SourcesWatchPreviewRows, SourcesWatchPreviewRowsLabel, Texts.T("settings.unitCount"),
            Config.SourcesWatchPreviewRowsMinimum, Config.SourcesWatchPreviewRowsMaximum, true);
        yield return (ExportConfirmFilesInput, ExportConfirmFiles, ExportConfirmFilesLabel, Texts.T("settings.unitCount"),
            Config.ExportConfirmFilesMinimum, Config.ExportConfirmFilesMaximum, true);
        yield return (ExportConfirmGiBInput, ExportConfirmGiB, ExportConfirmGiBLabel, Texts.T("settings.unitGiB"),
            Config.ExportConfirmGiBMinimum, Config.ExportConfirmGiBMaximum, true);
        yield return (PosterCacheLimitMiBInput, PosterCacheLimitMiB, PosterCacheLimitMiBLabel, Texts.T("settings.unitMiB"),
            Config.PosterCacheLimitMiBMinimum, Config.PosterCacheLimitMiBMaximum, true);
        yield return (PosterCacheFileLimitInput, PosterCacheFileLimit, PosterCacheFileLimitLabel, Texts.T("settings.unitCount"),
            Config.PosterCacheFileLimitMinimum, Config.PosterCacheFileLimitMaximum, true);
        yield return (AudioProbeCacheLimitMiBInput, AudioProbeCacheLimitMiB, AudioProbeCacheLimitMiBLabel, Texts.T("settings.unitMiB"),
            Config.AudioProbeCacheLimitMiBMinimum, Config.AudioProbeCacheLimitMiBMaximum, true);
        yield return (AudioProbeCacheEntriesInput, AudioProbeCacheEntries, AudioProbeCacheEntriesLabel, Texts.T("settings.unitCount"),
            Config.AudioProbeCacheEntriesMinimum, Config.AudioProbeCacheEntriesMaximum, true);
        yield return (ThumbnailCacheTilesInput, ThumbnailCacheTiles, ThumbnailCacheTilesLabel, Texts.T("settings.unitCount"),
            Config.ThumbnailCacheTilesMinimum, Config.ThumbnailCacheTilesMaximum, true);
        yield return (ClipboardUrlLimitInput, ClipboardUrlLimit, ClipboardUrlLimitLabel, Texts.T("settings.unitCount"),
            Config.ClipboardUrlLimitMinimum, Config.ClipboardUrlLimitMaximum, true);
        yield return (ClipboardTextLimitKiBInput, ClipboardTextLimitKiB, ClipboardTextLimitKiBLabel, Texts.T("settings.unitKiB"),
            Config.ClipboardTextLimitKiBMinimum, Config.ClipboardTextLimitKiBMaximum, true);
        yield return (GalleryImageCacheMiBInput, GalleryImageCacheMiB, GalleryImageCacheMiBLabel, Texts.T("settings.unitMiB"),
            Config.GalleryImageCacheMiBMinimum, Config.GalleryImageCacheMiBMaximum, true);
        yield return (GalleryPreloadAheadInput, GalleryPreloadAhead, GalleryPreloadAheadLabel, Texts.T("settings.unitCount"),
            Config.GalleryPreloadAheadMinimum, Config.GalleryPreloadAheadMaximum, true);
        yield return (GalleryPreloadBehindInput, GalleryPreloadBehind, GalleryPreloadBehindLabel, Texts.T("settings.unitCount"),
            Config.GalleryPreloadBehindMinimum, Config.GalleryPreloadBehindMaximum, true);
        yield return (ImageTileDiskCacheMiBInput, ImageTileDiskCacheMiB, ImageTileDiskCacheMiBLabel, Texts.T("settings.unitMiB"),
            Config.ImageTileDiskCacheMiBMinimum, Config.ImageTileDiskCacheMiBMaximum, true);
        yield return (PixelBufferReleaseSecondsInput, PixelBufferReleaseSeconds, PixelBufferReleaseSecondsLabel, Texts.T("settings.unitSeconds"),
            Config.PixelBufferReleaseSecondsMinimum, Config.PixelBufferReleaseSecondsMaximum, true);
        yield return (ImportMaxFilesPerBatchInput, ImportMaxFilesPerBatch, ImportMaxFilesPerBatchLabel, Texts.T("settings.unitCount"),
            Config.ImportMaxFilesPerBatchMinimum, Config.ImportMaxFilesPerBatchMaximum, true);
        yield return (ImportMaxBatchGiBInput, ImportMaxBatchGiB, ImportMaxBatchGiBLabel, Texts.T("settings.unitGiB"),
            Config.ImportMaxBatchGiBMinimum, Config.ImportMaxBatchGiBMaximum, true);
        yield return (ImportMaxFileMiBInput, ImportMaxFileMiB, ImportMaxFileMiBLabel, Texts.T("settings.unitMiB"),
            Config.ImportMaxFileMiBMinimum, Config.ImportMaxFileMiBMaximum, true);
        yield return (ImportMaxTotalFilesInput, ImportMaxTotalFiles, ImportMaxTotalFilesLabel, Texts.T("settings.unitCount"),
            Config.ImportMaxTotalFilesMinimum, Config.ImportMaxTotalFilesMaximum, true);
        yield return (ImportMaxTagsPerBatchInput, ImportMaxTagsPerBatch, ImportMaxTagsPerBatchLabel, Texts.T("settings.unitCount"),
            Config.ImportMaxTagsPerBatchMinimum, Config.ImportMaxTagsPerBatchMaximum, true);
        yield return (ImportMaxBatchesInput, ImportMaxBatches, ImportMaxBatchesLabel, Texts.T("settings.unitCount"),
            Config.ImportMaxBatchesMinimum, Config.ImportMaxBatchesMaximum, true);
        yield return (FolderSourceMaxFilesInput, FolderSourceMaxFiles, FolderSourceMaxFilesLabel, Texts.T("settings.unitCount"),
            Config.FolderSourceMaxFilesMinimum, Config.FolderSourceMaxFilesMaximum, true);
        yield return (FolderSourceMaxRootsInput, FolderSourceMaxRoots, FolderSourceMaxRootsLabel, Texts.T("settings.unitCount"),
            Config.FolderSourceMaxRootsMinimum, Config.FolderSourceMaxRootsMaximum, true);
        yield return (FolderSourceHashParallelismInput, FolderSourceHashParallelism, FolderSourceHashParallelismLabel, Texts.T("settings.unitCount"),
            Config.FolderSourceHashParallelismMinimum, Config.FolderSourceHashParallelismMaximum, true);
        yield return (FolderSourceHashMaxFileGiBInput, FolderSourceHashMaxFileGiB, FolderSourceHashMaxFileGiBLabel, Texts.T("settings.unitGiB"),
            Config.FolderSourceHashMaxFileGiBMinimum, Config.FolderSourceHashMaxFileGiBMaximum, true);
        yield return (FolderSourceRescanMinutesInput, FolderSourceRescanMinutes, FolderSourceRescanMinutesLabel, Texts.T("settings.unitMinutes"),
            Config.FolderSourceRescanMinutesMinimum, Config.FolderSourceRescanMinutesMaximum, true);
        yield return (FolderSourceCatalogLimitMiBInput, FolderSourceCatalogLimitMiB, FolderSourceCatalogLimitMiBLabel, Texts.T("settings.unitMiB"),
            Config.FolderSourceCatalogLimitMiBMinimum, Config.FolderSourceCatalogLimitMiBMaximum, true);
        yield return (FolderSourceGalleryHashWindowInput, FolderSourceGalleryHashWindow, FolderSourceGalleryHashWindowLabel, Texts.T("settings.unitCount"),
            Config.FolderSourceGalleryHashWindowMinimum, Config.FolderSourceGalleryHashWindowMaximum, true);
        yield return (MediaIndexMaxEntriesInput, MediaIndexMaxEntries, MediaIndexMaxEntriesLabel, Texts.T("settings.unitCount"),
            Config.MediaIndexMaxEntriesMinimum, Config.MediaIndexMaxEntriesMaximum, true);
        yield return (MediaIndexMaxThreadsInput, MediaIndexMaxThreads, MediaIndexMaxThreadsLabel, Texts.T("settings.unitCount"),
            Config.MediaIndexMaxThreadsMinimum, Config.MediaIndexMaxThreadsMaximum, true);
        yield return (ImportCatalogLimitMiBInput, ImportCatalogLimitMiB, ImportCatalogLimitMiBLabel, Texts.T("settings.unitMiB"),
            Config.ImportCatalogLimitMiBMinimum, Config.ImportCatalogLimitMiBMaximum, true);
        foreach (var field in StatisticsNumericFields()) yield return field;
        foreach (var field in ReaderNumericFields()) yield return field;
        foreach (var field in BooruSearchNumericFields()) yield return field;
        foreach (var field in YtDlpNumericFields()) yield return field;
        foreach (var field in TagQueueNumericFields()) yield return field;
        foreach (var field in BooruGalleryNumericFields()) yield return field;
        foreach (var input in new[] { CustomSchemeCountInput, CustomSchemeLengthInput })
            yield return (input, input.Value, input == CustomSchemeCountInput ? CustomSchemeCountFieldLabel.Text! : CustomSchemeLengthFieldLabel.Text!,
                string.Empty, input.Minimum, input.Maximum, true);
        foreach (var field in BooruListNumericFields()) yield return field;
        foreach (var field in ViewerNumericFields()) yield return field;
        foreach (var field in HeaderTaglineNumericFields()) yield return field;
        foreach (var field in AccentEffectsNumericFields()) yield return field;
        foreach (var field in DesignTokenNumericFields()) yield return field;
        foreach (var field in QuickTagNumericFields()) yield return field;
        foreach (var field in LimitsNumericFields()) yield return field;
        foreach (var field in BoardSuggestionNumericFields()) yield return field;
        foreach (var field in ViewerBackdropNumericFields()) yield return field;
    }

    private void ClearFieldErrors()
    {
        _firstInvalidInput = null;
        ErrorDetails = null;
        SettingsErrorDetails.IsExpanded = false;
        DownloadPathInputError.IsVisible = false;
        DownloadPathInputError.Text = null;
        GalleryFrameDirectoryInputError.IsVisible = false;
        GalleryFrameDirectoryInputError.Text = null;
        YtDlpExecutablePathInputError.IsVisible = false;
        YtDlpExecutablePathInputError.Text = null;
        _fieldHelpErrors.Clear();
        foreach (var field in NumericFields())
        {
            TextBlock error = FindSettingsFieldError(field.Input.Name + "Error")!;
            error.IsVisible = false;
            error.Text = null;

        }
        NotifyFieldHelpChanged();
    }

    private void ClearResetNumberError(NumericUpDown input)
    {
        TextBlock? error = VisibleFieldError(input);
        if (error != null)
        {
            error.IsVisible = false;
            error.Text = null;
            if (input == GallerySlideshowSecondsInput)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GallerySlideshowSecondsHelp)));
        }
        bool removedHelp = _fieldHelpErrors.Remove(input.Name!);
        if (removedHelp) NotifyFieldHelpChanged();
        if (_firstInvalidInput == input) _firstInvalidInput = null;
        if ((error != null || removedHelp) && _errorMessageState?.Key == "settings.notSaved"
            && _fieldHelpErrors.Count == 0 && !GallerySlideshowSecondsInputError.IsVisible)
            SetErrorMessage(null);
    }

    private void ClearGalleryFrameDirectoryError()
    {
        TextBlock? error = VisibleFieldError(GalleryFrameDirectoryInput);
        if (error != null)
        {
            error.IsVisible = false;
            error.Text = null;
        }
        bool removedHelp = _fieldHelpErrors.Remove(GalleryFrameDirectoryInput.Name!);
        if (removedHelp) NotifyFieldHelpChanged();
        if (_firstInvalidInput == GalleryFrameDirectoryInput) _firstInvalidInput = null;
        if ((error != null || removedHelp) && _errorMessageState?.Key == "settings.notSaved" && _fieldHelpErrors.Count == 0)
            SetErrorMessage(null);
    }

    private void ShowGalleryFrameDirectoryError(Func<string> message)
    {
        GalleryFrameDirectoryInputError.Text = message();
        GalleryFrameDirectoryInputError.IsVisible = true;
        SetFieldErrorHelp(GalleryFrameDirectoryInput, message);
        _firstInvalidInput ??= GalleryFrameDirectoryInput;
    }

    private bool ValidateGalleryFrameDirectoryDraft(bool focusError = true)
    {
        string value = GalleryFrameDirectory;
        string trimmed = value.Trim();
        bool invalidPath = value.Length > 4096 || value.Any(char.IsControl)
            || (!string.IsNullOrWhiteSpace(trimmed) && !System.IO.Path.IsPathFullyQualified(trimmed));
        bool exportConflict = !invalidPath && !string.IsNullOrWhiteSpace(trimmed)
            && !GalleryFrameFile.IsDedicatedFolder(trimmed, _config.LastExportDirectory);
        if (!invalidPath && !exportConflict)
        {
            ClearGalleryFrameDirectoryError();
            return true;
        }
        Func<string> message = exportConflict
            ? () => Texts.T("settings.galleryFrameDirectoryExportConflict")
            : () => Texts.T("profile.error.folderAbsolute");
        ShowGalleryFrameDirectoryError(message);
        return FinishFieldValidation(focusError);
    }

    private static readonly char[] UnitOpeningParentheses = ['(', '（'];

    internal static string FieldLabelWithUnit(string label, string unit)
    {
        if (string.IsNullOrWhiteSpace(unit)) return label;
        if (ContainsParenthesizedUnit(label, unit))
            return label;
        // Help can spell out a unit and also provide its abbreviation in half-width or full-width parentheses, e.g. MiB/s or MiB/min.
        int abbreviationStart = unit.LastIndexOfAny(UnitOpeningParentheses);
        if (abbreviationStart >= 0)
        {
            char closing = unit[abbreviationStart] == '（' ? '）' : ')';
            int abbreviationEnd = unit.IndexOf(closing, abbreviationStart + 1);
            if (abbreviationEnd > abbreviationStart + 1)
            {
                string abbreviation = unit[(abbreviationStart + 1)..abbreviationEnd];
                if (ContainsParenthesizedUnit(label, abbreviation))
                    return label;
            }
            else if (label.Contains(unit[abbreviationStart..], StringComparison.OrdinalIgnoreCase))
            {
                return label;
            }
        }
        return label + " (" + unit + ")";
    }

    private static bool ContainsParenthesizedUnit(string label, string unit) =>
        label.Contains("(" + unit + ")", StringComparison.OrdinalIgnoreCase)
        || label.Contains("（" + unit + "）", StringComparison.OrdinalIgnoreCase);

    // Parse validation runs before the existing shared Config validation/commit path.
    // Never replace malformed text with a previous NumericUpDown.Value.
    private bool ValidateNumericDraft(bool focusError = true)
    {
        foreach (var field in NumericFields())
        {
            if (!IsStatisticsFieldActive(field.Input) || (field.Input == HeaderTaglineIntervalMinutesInput && !HeaderTaglineIntervalEnabled)) continue;
            string? key = NumericDraftError(field.Input.Text, field.Input.ParsingNumberStyle, field.Input.NumberFormat,
                DataValidationErrors.GetHasErrors(field.Input), field.Value, field.Min, field.Max, field.Integer);
            if (key == null) continue;
            // Keep the failure kind, but resolve the field label/unit in the current language.
            string messageKey = key;
            NumericUpDown input = field.Input;
            Func<string> message = () => RenderNumericFieldError(input, messageKey);
            TextBlock error = FindSettingsFieldError(field.Input.Name + "Error")!;
            error.Text = message();
            error.IsVisible = true;
            SetFieldErrorHelp(field.Input, message);
            _firstInvalidInput ??= field.Input;
        }
        _firstInvalidInput ??= UpdateBrowserSchemeDraft();
        ValidateAdaptiveRecheckOrder();
        return FinishFieldValidation(focusError) && ValidateBooruListDraft(focusError) && ValidateYtDlpPath(focusError);
    }

    // Validate the raw draft as well as Value: a rejected edit can leave Value at
    // its last accepted number (or a control boundary). Neither is the user's text.
    internal static string? NumericDraftError(string? text, NumberStyles style, IFormatProvider? format,
        bool hasBindingErrors, decimal? value, decimal minimum, decimal maximum, bool integer)
    {
        bool InvalidNumber(decimal? number) => !number.HasValue || number < minimum || number > maximum ||
            (integer ? decimal.Truncate(number.Value) != number.Value : !Config.TryConvertBandwidthMiB(number.Value, out _));
        if (!decimal.TryParse(text, style, format, out decimal raw) || hasBindingErrors)
            return "settings.fieldNumber";
        return InvalidNumber(raw) || InvalidNumber(value) || (!integer && Config.IsBandwidthRoundedToZero(text, raw))
            ? integer ? "settings.fieldInteger" : "settings.bandwidthRange"
            : null;
    }

    private string RenderNumericFieldError(NumericUpDown input, string key)
    {
        var field = NumericFields().First(field => field.Input == input);
        return key switch
        {
            "settings.fieldInteger" => Texts.T(key, FieldLabelWithUnit(field.Label, field.Unit), field.Min, field.Max),
            "settings.bandwidthRange" => Texts.T(key, field.Label, decimal.Floor(field.Max)),
            _ => Texts.T(key, FieldLabelWithUnit(field.Label, field.Unit))
        };
    }

    private void RefreshFieldErrorMessages()
    {
        // Rendering only: preserve rejected drafts, first-error focus, probe results,
        // technical details and the user's expander state. Do not validate again.
        foreach (var field in _fieldHelpErrors)
        {
            TextBlock error = FindSettingsFieldError(field.Key + "Error")!;
            error.Text = field.Value();
        }
        if (GallerySlideshowSecondsInputError.IsVisible)
            GallerySlideshowSecondsInputError.Text = Texts.T("settings.fieldInteger", GallerySlideshowSecondsLabel, 1, 300);
        NotifyFieldHelpChanged();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GallerySlideshowSecondsHelp)));
    }

    // The visible field error is what explains a failed save. It can sit well below its input (hints,
    // preview and check button in between), so a small window or large text would otherwise keep it off
    // screen while only the input's own row was revealed.
    private TextBlock? FindSettingsFieldError(string name) => this.FindControl<TextBlock>(name)
        ?? BooruListError(name) ?? BoardSuggestionError(name) ?? CatalogLimitError(name);

    private TextBlock? VisibleFieldError(Control input)
        => input.Name != null && FindSettingsFieldError(input.Name + "Error") is { IsVisible: true } error ? error : null;

    private Control FieldRevealTarget(Control input) => VisibleFieldError(input) ?? input.Parent as Control ?? input;

    private bool FinishFieldValidation(bool focusError = true)
    {
        if (_firstInvalidInput == null) return true;
        Control first = _firstInvalidInput;
        string? rawDraft = (first as NumericUpDown)?.Text;
        // R6: every field with an error opens its group, not only the first one that takes the focus.
        SweepGroups();
        SetErrorMessage("settings.notSaved");
        SetStatusMessage("settings.unsaved");
        if (!focusError) return false;
        if (IsModifiedFilterActive && IsHiddenByModifiedFilter(first)) SetModifiedFilterActive(false);
        SelectCategoryContaining(first);
        if (SettingsConditional.HiddenRowsAround(first).Count > 0) _conditionalReveal.Reveal(first);
        QueueInvalidFieldFocus(first, rawDraft);
        return false;
    }

    private void QueueInvalidFieldFocus(Control field, string? capturedRawDraft = null)
    {
        NumericUpDown? numeric = field as NumericUpDown;
        string? rawDraft = capturedRawDraft ?? numeric?.Text;
        OpenSettingsPath(field);
        long revision = ++_errorRevealRevision;
        long searchRevision = ++_searchJumpRevision;
        string category = _selectedCategoryId;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosed || revision != _errorRevealRevision || searchRevision != _searchJumpRevision
                || category != _selectedCategoryId) return;
            TopLevel? top = TopLevel.GetTopLevel(field) ?? TopLevel.GetTopLevel(this);
            top?.UpdateLayout();
            if (!field.IsEffectivelyVisible) top?.UpdateLayout();
            if (!field.IsEffectivelyVisible) return;
            numeric?.ApplyTemplate();
            if (numeric != null && numeric.Text != rawDraft)
                numeric.SetCurrentValue(NumericUpDown.TextProperty, rawDraft);
            (field.Parent as Control ?? field).BringIntoView();
            if (numeric != null)
                numeric.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(text => text.Name == "PART_TextBox")?.Focus(NavigationMethod.Tab);
            else field.Focus(NavigationMethod.Tab);
            VisibleFieldError(field)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
