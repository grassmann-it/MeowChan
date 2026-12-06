using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private decimal? _updateIntervalHours;
    private decimal? _updateRetryMinutes;

    public decimal? UpdateIntervalHours { get => _updateIntervalHours; set => SetField(ref _updateIntervalHours, value, nameof(UpdateIntervalHours)); }
    public decimal? UpdateRetryMinutes { get => _updateRetryMinutes; set => SetField(ref _updateRetryMinutes, value, nameof(UpdateRetryMinutes)); }
    public string UpdateIntervalLabel => Texts.T("updates.interval");
    public string UpdateRetryLabel => Texts.T("updates.retry");
    public string UpdateIntervalHint => Texts.T("updates.intervalHint", Config.UpdateIntervalDefaultHours, Config.UpdateIntervalMinimumHours, Config.UpdateIntervalMaximumHours);
    public string UpdateRetryHint => Texts.T("updates.retryHint", Config.UpdateRetryDefaultMinutes, Config.UpdateRetryMinimumMinutes, Config.UpdateRetryMaximumMinutes);
    public string UpdateIntervalHelp => FieldHelp(nameof(UpdateIntervalInput), UpdateIntervalHint);
    public string UpdateRetryHelp => FieldHelp(nameof(UpdateRetryInput), UpdateRetryHint);
    public decimal UpdateIntervalMinimum => Config.UpdateIntervalMinimumHours;
    public decimal UpdateIntervalMaximum => Config.UpdateIntervalMaximumHours;
    public decimal UpdateRetryMinimum => Config.UpdateRetryMinimumMinutes;
    public decimal UpdateRetryMaximum => Config.UpdateRetryMaximumMinutes;

    private void LoadUpdateScheduleDraft(Config config)
    {
        Config.UpdateSchedule schedule = config.GetUpdateSchedule().Clamped();
        UpdateIntervalHours = schedule.IntervalHours;
        UpdateRetryMinutes = schedule.RetryMinutes;
        ResetNumber(UpdateIntervalInput, schedule.IntervalHours);
        ResetNumber(UpdateRetryInput, schedule.RetryMinutes);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> UpdateNumericFields()
    {
        yield return (UpdateIntervalInput, UpdateIntervalHours, UpdateIntervalLabel, Texts.T("settings.unitHours"), UpdateIntervalMinimum, UpdateIntervalMaximum, true);
        yield return (UpdateRetryInput, UpdateRetryMinutes, UpdateRetryLabel, Texts.T("settings.unitMinutes"), UpdateRetryMinimum, UpdateRetryMaximum, true);
    }
}
