using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Storage;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _checkInactiveMediaOnlyOnChange;
    private decimal? _completedMediaVerificationHours;
    private decimal? _completedMediaVerificationsPerMinute;
    private decimal? _mediaVerificationHistoryLimit;

    public bool CheckInactiveMediaOnlyOnChange
    {
        get => _checkInactiveMediaOnlyOnChange;
        set => SetField(ref _checkInactiveMediaOnlyOnChange, value, nameof(CheckInactiveMediaOnlyOnChange));
    }

    public string CheckInactiveMediaOnlyOnChangeLabel => Texts.T("downloadStorage.checkInactiveMediaOnlyOnChange");
    public string CheckInactiveMediaOnlyOnChangeHint => Texts.T("downloadStorage.checkInactiveMediaOnlyOnChangeHint");

    public decimal? CompletedMediaVerificationHours
    {
        get => _completedMediaVerificationHours;
        set => SetField(ref _completedMediaVerificationHours, value, nameof(CompletedMediaVerificationHours));
    }

    public decimal? CompletedMediaVerificationsPerMinute
    {
        get => _completedMediaVerificationsPerMinute;
        set => SetField(ref _completedMediaVerificationsPerMinute, value, nameof(CompletedMediaVerificationsPerMinute));
    }

    public decimal? MediaVerificationHistoryLimit
    {
        get => _mediaVerificationHistoryLimit;
        set => SetField(ref _mediaVerificationHistoryLimit, value, nameof(MediaVerificationHistoryLimit));
    }

    public decimal MediaVerificationHistoryLimitMinimum => VerifiedManifestStamp.HistoryMinimum;
    public decimal MediaVerificationHistoryLimitMaximum => VerifiedManifestStamp.HistoryMaximum;
    public decimal WriterManifestCacheMiBMinimum => MediaStore.WriterManifestCacheMinMiB;
    public decimal WriterManifestCacheMiBMaximum => MediaStore.WriterManifestCacheMaxMiB;
    public decimal CompletedMediaVerificationHoursMinimum => DownloadQueue.CompletedMediaVerificationMinHours;
    public decimal CompletedMediaVerificationHoursMaximum => DownloadQueue.CompletedMediaVerificationMaxHours;
    public decimal CompletedMediaVerificationsPerMinuteMinimum => DownloadQueue.CompletedMediaVerificationsMinPerMinute;
    public decimal CompletedMediaVerificationsPerMinuteMaximum => DownloadQueue.CompletedMediaVerificationsMaxPerMinute;

    public string DownloadsPerformanceTitle => Texts.T("settings.downloads.performanceTitle");
    public string DownloadsPerformanceIntro => Texts.T("settings.downloads.performanceIntro");
    public string CompletedMediaVerificationHoursLabel => Texts.T("downloadStorage.verificationHours");
    public string CompletedMediaVerificationHoursHint => Texts.T("downloadStorage.verificationHoursHint",
        DownloadQueue.CompletedMediaVerificationDefaultHours, DownloadQueue.CompletedMediaVerificationMinHours,
        DownloadQueue.CompletedMediaVerificationMaxHours);
    public string CompletedMediaVerificationHoursHelp => FieldHelp(nameof(CompletedMediaVerificationHoursInput),
        Texts.T("settings.unitHours") + ". " + CompletedMediaVerificationHoursHint);
    public string CompletedMediaVerificationsPerMinuteLabel => Texts.T("downloadStorage.verificationsPerMinute");
    public string CompletedMediaVerificationsPerMinuteHint => Texts.T("downloadStorage.verificationsPerMinuteHint",
        DownloadQueue.CompletedMediaVerificationsDefaultPerMinute, DownloadQueue.CompletedMediaVerificationsMinPerMinute,
        DownloadQueue.CompletedMediaVerificationsMaxPerMinute);
    public string CompletedMediaVerificationsPerMinuteHelp => FieldHelp(nameof(CompletedMediaVerificationsPerMinuteInput),
        Texts.T("downloadStorage.unitFilesPerMinute") + ". " + CompletedMediaVerificationsPerMinuteHint);

    public string MediaVerificationHistoryLimitLabel => Texts.T("downloadStorage.verificationHistory");
    public string MediaVerificationHistoryLimitHint => Texts.T("downloadStorage.verificationHistoryHint",
        VerifiedManifestStamp.HistoryDefault, VerifiedManifestStamp.HistoryMinimum, VerifiedManifestStamp.HistoryMaximum);
    public string MediaVerificationHistoryLimitHelp => FieldHelp(nameof(MediaVerificationHistoryLimitInput),
        Texts.T("settings.unitCount") + ". " + MediaVerificationHistoryLimitHint);

    private void LoadMediaVerificationDraft(Config config)
    {
        CheckInactiveMediaOnlyOnChange = config.CheckInactiveMediaOnlyOnChange;
        CompletedMediaVerificationHours = config.CompletedMediaVerificationHours;
        CompletedMediaVerificationsPerMinute = config.CompletedMediaVerificationsPerMinute;
        MediaVerificationHistoryLimit = config.MediaVerificationHistoryLimit;
        WriterManifestCacheMiB = config.WriterManifestCacheMiB;
        ResetNumber(CompletedMediaVerificationHoursInput, config.CompletedMediaVerificationHours);
        ResetNumber(CompletedMediaVerificationsPerMinuteInput, config.CompletedMediaVerificationsPerMinute);
        ResetNumber(MediaVerificationHistoryLimitInput, config.MediaVerificationHistoryLimit);
        ResetNumber(WriterManifestCacheMiBInput, config.WriterManifestCacheMiB);
    }

    private void ApplyMediaVerificationDraft(Config candidate)
    {
        candidate.CheckInactiveMediaOnlyOnChange = CheckInactiveMediaOnlyOnChange;
        candidate.CompletedMediaVerificationHours = GetInteger(CompletedMediaVerificationHours, CompletedMediaVerificationHoursLabel,
            DownloadQueue.CompletedMediaVerificationMinHours, DownloadQueue.CompletedMediaVerificationMaxHours);
        candidate.CompletedMediaVerificationsPerMinute = GetInteger(CompletedMediaVerificationsPerMinute, CompletedMediaVerificationsPerMinuteLabel,
            DownloadQueue.CompletedMediaVerificationsMinPerMinute, DownloadQueue.CompletedMediaVerificationsMaxPerMinute);
        candidate.MediaVerificationHistoryLimit = GetInteger(MediaVerificationHistoryLimit, MediaVerificationHistoryLimitLabel,
            VerifiedManifestStamp.HistoryMinimum, VerifiedManifestStamp.HistoryMaximum);
        candidate.WriterManifestCacheMiB = GetInteger(WriterManifestCacheMiB, WriterManifestCacheMiBLabel,
            MediaStore.WriterManifestCacheMinMiB, MediaStore.WriterManifestCacheMaxMiB);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> MediaVerificationNumericFields()
    {
        yield return (CompletedMediaVerificationHoursInput, CompletedMediaVerificationHours, CompletedMediaVerificationHoursLabel,
            Texts.T("settings.unitHours"), CompletedMediaVerificationHoursMinimum, CompletedMediaVerificationHoursMaximum, true);
        yield return (CompletedMediaVerificationsPerMinuteInput, CompletedMediaVerificationsPerMinute, CompletedMediaVerificationsPerMinuteLabel,
            Texts.T("downloadStorage.unitFilesPerMinute"), CompletedMediaVerificationsPerMinuteMinimum, CompletedMediaVerificationsPerMinuteMaximum, true);
        yield return (MediaVerificationHistoryLimitInput, MediaVerificationHistoryLimit, MediaVerificationHistoryLimitLabel,
            Texts.T("settings.unitCount"), MediaVerificationHistoryLimitMinimum, MediaVerificationHistoryLimitMaximum, true);
        yield return (WriterManifestCacheMiBInput, WriterManifestCacheMiB, WriterManifestCacheMiBLabel,
            Texts.T("settings.unitMiB"), WriterManifestCacheMiBMinimum, WriterManifestCacheMiBMaximum, true);
    }

    private void RaiseMediaVerificationTextsChanged() => Raise(
        [nameof(DownloadsPerformanceTitle), nameof(DownloadsPerformanceIntro),
         nameof(CheckInactiveMediaOnlyOnChangeLabel), nameof(CheckInactiveMediaOnlyOnChangeHint),
         nameof(CompletedMediaVerificationHoursLabel), nameof(CompletedMediaVerificationHoursHint), nameof(CompletedMediaVerificationHoursHelp),
         nameof(CompletedMediaVerificationsPerMinuteLabel), nameof(CompletedMediaVerificationsPerMinuteHint), nameof(CompletedMediaVerificationsPerMinuteHelp),
         nameof(MediaVerificationHistoryLimitLabel), nameof(MediaVerificationHistoryLimitHint), nameof(MediaVerificationHistoryLimitHelp)]);
}
