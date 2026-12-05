using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _checkInactiveMediaOnlyOnChange;
    private decimal? _completedMediaVerificationHours;
    private decimal? _completedMediaVerificationsPerMinute;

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

    public decimal CompletedMediaVerificationHoursMinimum => DownloadQueue.CompletedMediaVerificationMinHours;
    public decimal CompletedMediaVerificationHoursMaximum => DownloadQueue.CompletedMediaVerificationMaxHours;
    public decimal CompletedMediaVerificationsPerMinuteMinimum => DownloadQueue.CompletedMediaVerificationsMinPerMinute;
    public decimal CompletedMediaVerificationsPerMinuteMaximum => DownloadQueue.CompletedMediaVerificationsMaxPerMinute;

    public string CompletedMediaVerificationHoursLabel => Texts.T("downloadStorage.verificationHours");
    public string CompletedMediaVerificationHoursHint => Texts.T("downloadStorage.verificationHoursHint",
        DownloadQueue.CompletedMediaVerificationDefaultHours, DownloadQueue.CompletedMediaVerificationMinHours,
        DownloadQueue.CompletedMediaVerificationMaxHours);
    public string CompletedMediaVerificationHoursHelp => FieldHelp(nameof(CompletedMediaVerificationHoursInput), CompletedMediaVerificationHoursHint);
    public string CompletedMediaVerificationsPerMinuteLabel => Texts.T("downloadStorage.verificationsPerMinute");
    public string CompletedMediaVerificationsPerMinuteHint => Texts.T("downloadStorage.verificationsPerMinuteHint",
        DownloadQueue.CompletedMediaVerificationsDefaultPerMinute, DownloadQueue.CompletedMediaVerificationsMinPerMinute,
        DownloadQueue.CompletedMediaVerificationsMaxPerMinute);
    public string CompletedMediaVerificationsPerMinuteHelp => FieldHelp(nameof(CompletedMediaVerificationsPerMinuteInput), CompletedMediaVerificationsPerMinuteHint);

    private void LoadMediaVerificationDraft(Config config)
    {
        CheckInactiveMediaOnlyOnChange = config.CheckInactiveMediaOnlyOnChange;
        CompletedMediaVerificationHours = config.CompletedMediaVerificationHours;
        CompletedMediaVerificationsPerMinute = config.CompletedMediaVerificationsPerMinute;
        ResetNumber(CompletedMediaVerificationHoursInput, config.CompletedMediaVerificationHours);
        ResetNumber(CompletedMediaVerificationsPerMinuteInput, config.CompletedMediaVerificationsPerMinute);
    }

    private void ApplyMediaVerificationDraft(Config candidate)
    {
        candidate.CheckInactiveMediaOnlyOnChange = CheckInactiveMediaOnlyOnChange;
        candidate.CompletedMediaVerificationHours = GetInteger(CompletedMediaVerificationHours, CompletedMediaVerificationHoursLabel,
            DownloadQueue.CompletedMediaVerificationMinHours, DownloadQueue.CompletedMediaVerificationMaxHours);
        candidate.CompletedMediaVerificationsPerMinute = GetInteger(CompletedMediaVerificationsPerMinute, CompletedMediaVerificationsPerMinuteLabel,
            DownloadQueue.CompletedMediaVerificationsMinPerMinute, DownloadQueue.CompletedMediaVerificationsMaxPerMinute);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> MediaVerificationNumericFields()
    {
        yield return (CompletedMediaVerificationHoursInput, CompletedMediaVerificationHours, CompletedMediaVerificationHoursLabel,
            Texts.T("settings.unitHours"), CompletedMediaVerificationHoursMinimum, CompletedMediaVerificationHoursMaximum, true);
        yield return (CompletedMediaVerificationsPerMinuteInput, CompletedMediaVerificationsPerMinute, CompletedMediaVerificationsPerMinuteLabel,
            Texts.T("downloadStorage.unitFilesPerMinute"), CompletedMediaVerificationsPerMinuteMinimum, CompletedMediaVerificationsPerMinuteMaximum, true);
    }

    private void RaiseMediaVerificationTextsChanged() => Raise(
        [nameof(CheckInactiveMediaOnlyOnChangeLabel), nameof(CheckInactiveMediaOnlyOnChangeHint),
         nameof(CompletedMediaVerificationHoursLabel), nameof(CompletedMediaVerificationHoursHint),
         nameof(CompletedMediaVerificationsPerMinuteLabel), nameof(CompletedMediaVerificationsPerMinuteHint)]);
}
