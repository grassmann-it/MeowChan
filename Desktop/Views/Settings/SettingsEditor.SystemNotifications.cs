using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>Draft bindings and validation for background system notifications (Downloads/Imports/Exports, foreground rule, quiet hours, minimum interval).</summary>
public partial class SettingsEditor
{
    private bool _systemNotifyDownloads;
    private bool _systemNotifyImports;
    private bool _systemNotifyExports;
    private bool _systemNotificationsOnlyWhenInBackground = true;
    private bool _systemNotificationQuietHoursEnabled;
    private string _systemNotificationQuietHoursStart = Config.SystemNotificationQuietHoursStartDefault;
    private string _systemNotificationQuietHoursEnd = Config.SystemNotificationQuietHoursEndDefault;
    private decimal? _systemNotificationsMinIntervalMinutes = Config.SystemNotificationsMinIntervalMinutesDefault;

    private static readonly string[] SystemNotificationQuietHoursDerivedProperties =
    [
        nameof(SystemNotificationQuietHoursStartHelp),
        nameof(SystemNotificationQuietHoursStartError),
        nameof(HasSystemNotificationQuietHoursStartError),
        nameof(SystemNotificationQuietHoursEndHelp),
        nameof(SystemNotificationQuietHoursEndError),
        nameof(HasSystemNotificationQuietHoursEndError)
    ];

    public string SystemNotificationsHeading => Texts.T("settings.systemNotifications.heading");
    public string SystemNotificationsHint => Texts.T("settings.systemNotifications.hint");
    public string SystemNotifyDownloadsLabel => Texts.T("settings.systemNotifications.downloads");
    public string SystemNotifyDownloadsHint => Texts.T("settings.systemNotifications.downloadsHint");
    public string SystemNotifyImportsLabel => Texts.T("settings.systemNotifications.imports");
    public string SystemNotifyImportsHint => Texts.T("settings.systemNotifications.importsHint");
    public string SystemNotifyExportsLabel => Texts.T("settings.systemNotifications.exports");
    public string SystemNotifyExportsHint => Texts.T("settings.systemNotifications.exportsHint");
    public string SystemNotificationsOnlyWhenInBackgroundLabel => Texts.T("settings.systemNotifications.onlyBackground");
    public string SystemNotificationsOnlyWhenInBackgroundHint => Texts.T("settings.systemNotifications.onlyBackgroundHint");
    public string SystemNotificationsMinIntervalMinutesLabel => Texts.T("settings.systemNotifications.minInterval");
    public string SystemNotificationsMinIntervalMinutesHint => Texts.T("settings.systemNotifications.minIntervalHint",
        Config.SystemNotificationsMinIntervalMinutesDefault,
        Config.SystemNotificationsMinIntervalMinutesMinimum,
        Config.SystemNotificationsMinIntervalMinutesMaximum);
    public string SystemNotificationsMinIntervalMinutesHelp =>
        FieldHelp(nameof(SystemNotificationsMinIntervalMinutesInput), SystemNotificationsMinIntervalMinutesHint);
    public decimal SystemNotificationsMinIntervalMinutesMinimum => Config.SystemNotificationsMinIntervalMinutesMinimum;
    public decimal SystemNotificationsMinIntervalMinutesMaximum => Config.SystemNotificationsMinIntervalMinutesMaximum;

    public string SystemNotificationQuietHoursEnabledLabel => Texts.T("settings.systemNotifications.quietHours");
    public string SystemNotificationQuietHoursEnabledHint => Texts.T("settings.systemNotifications.quietHoursHint");
    public string SystemNotificationQuietHoursStartLabel => Texts.T("settings.systemNotifications.quietHoursStart");
    public string SystemNotificationQuietHoursStartHint => Texts.T("settings.systemNotifications.quietHoursStartHint");
    public string SystemNotificationQuietHoursStartHelp =>
        SystemNotificationQuietHoursStartHint + (HasSystemNotificationQuietHoursStartError ? " " + SystemNotificationQuietHoursStartError : string.Empty);
    public bool HasSystemNotificationQuietHoursStartError =>
        _systemNotificationQuietHoursEnabled && !SystemNotificationSchedule.TryParseTime(_systemNotificationQuietHoursStart, out _);
    public string SystemNotificationQuietHoursStartError =>
        HasSystemNotificationQuietHoursStartError
            ? Texts.T("settings.systemNotifications.invalidTime", SystemNotificationQuietHoursStartLabel)
            : string.Empty;

    public string SystemNotificationQuietHoursEndLabel => Texts.T("settings.systemNotifications.quietHoursEnd");
    public string SystemNotificationQuietHoursEndHint => Texts.T("settings.systemNotifications.quietHoursEndHint");
    public string SystemNotificationQuietHoursEndHelp =>
        SystemNotificationQuietHoursEndHint + (HasSystemNotificationQuietHoursEndError ? " " + SystemNotificationQuietHoursEndError : string.Empty);
    public bool HasSystemNotificationQuietHoursEndError =>
        _systemNotificationQuietHoursEnabled && !SystemNotificationSchedule.TryParseTime(_systemNotificationQuietHoursEnd, out _);
    public string SystemNotificationQuietHoursEndError =>
        HasSystemNotificationQuietHoursEndError
            ? Texts.T("settings.systemNotifications.invalidTime", SystemNotificationQuietHoursEndLabel)
            : string.Empty;

    public bool SystemNotifyDownloads
    {
        get => _systemNotifyDownloads;
        set => SetField(ref _systemNotifyDownloads, value, nameof(SystemNotifyDownloads));
    }

    public bool SystemNotifyImports
    {
        get => _systemNotifyImports;
        set => SetField(ref _systemNotifyImports, value, nameof(SystemNotifyImports));
    }

    public bool SystemNotifyExports
    {
        get => _systemNotifyExports;
        set => SetField(ref _systemNotifyExports, value, nameof(SystemNotifyExports));
    }

    public bool SystemNotificationsOnlyWhenInBackground
    {
        get => _systemNotificationsOnlyWhenInBackground;
        set => SetField(ref _systemNotificationsOnlyWhenInBackground, value, nameof(SystemNotificationsOnlyWhenInBackground));
    }

    public decimal? SystemNotificationsMinIntervalMinutes
    {
        get => _systemNotificationsMinIntervalMinutes;
        set => SetField(ref _systemNotificationsMinIntervalMinutes, value, nameof(SystemNotificationsMinIntervalMinutes));
    }

    public bool SystemNotificationQuietHoursEnabled
    {
        get => _systemNotificationQuietHoursEnabled;
        set
        {
            if (_systemNotificationQuietHoursEnabled == value) return;
            SetField(ref _systemNotificationQuietHoursEnabled, value, nameof(SystemNotificationQuietHoursEnabled));
            Raise(SystemNotificationQuietHoursDerivedProperties);
        }
    }

    public string SystemNotificationQuietHoursStart
    {
        get => _systemNotificationQuietHoursStart;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_systemNotificationQuietHoursStart, next, StringComparison.Ordinal)) return;
            SetField(ref _systemNotificationQuietHoursStart, next, nameof(SystemNotificationQuietHoursStart));
            Raise(SystemNotificationQuietHoursDerivedProperties);
        }
    }

    public string SystemNotificationQuietHoursEnd
    {
        get => _systemNotificationQuietHoursEnd;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_systemNotificationQuietHoursEnd, next, StringComparison.Ordinal)) return;
            SetField(ref _systemNotificationQuietHoursEnd, next, nameof(SystemNotificationQuietHoursEnd));
            Raise(SystemNotificationQuietHoursDerivedProperties);
        }
    }

    private void LoadSystemNotificationsDraft(Config config)
    {
        SystemNotifyDownloads = config.SystemNotifyDownloads;
        SystemNotifyImports = config.SystemNotifyImports;
        SystemNotifyExports = config.SystemNotifyExports;
        SystemNotificationsOnlyWhenInBackground = config.SystemNotificationsOnlyWhenInBackground;
        SystemNotificationQuietHoursEnabled = config.SystemNotificationQuietHoursEnabled;
        SystemNotificationQuietHoursStart = config.SystemNotificationQuietHoursStart;
        SystemNotificationQuietHoursEnd = config.SystemNotificationQuietHoursEnd;
        SystemNotificationsMinIntervalMinutes = config.SystemNotificationsMinIntervalMinutes;
        ResetNumber(SystemNotificationsMinIntervalMinutesInput, config.SystemNotificationsMinIntervalMinutes);
    }

    private void ApplySystemNotificationsDraft(Config candidate)
    {
        candidate.SystemNotifyDownloads = SystemNotifyDownloads;
        candidate.SystemNotifyImports = SystemNotifyImports;
        candidate.SystemNotifyExports = SystemNotifyExports;
        candidate.SystemNotificationsOnlyWhenInBackground = SystemNotificationsOnlyWhenInBackground;
        candidate.SystemNotificationQuietHoursEnabled = SystemNotificationQuietHoursEnabled;
        candidate.SystemNotificationQuietHoursStart = SystemNotificationSchedule.TryParseTime(SystemNotificationQuietHoursStart, out TimeOnly start)
            ? SystemNotificationSchedule.FormatTime(start)
            : SystemNotificationSchedule.NormalizeTime(_config.SystemNotificationQuietHoursStart, Config.SystemNotificationQuietHoursStartDefault);
        candidate.SystemNotificationQuietHoursEnd = SystemNotificationSchedule.TryParseTime(SystemNotificationQuietHoursEnd, out TimeOnly end)
            ? SystemNotificationSchedule.FormatTime(end)
            : SystemNotificationSchedule.NormalizeTime(_config.SystemNotificationQuietHoursEnd, Config.SystemNotificationQuietHoursEndDefault);
        candidate.SystemNotificationsMinIntervalMinutes = GetInteger(SystemNotificationsMinIntervalMinutes,
            SystemNotificationsMinIntervalMinutesLabel,
            Config.SystemNotificationsMinIntervalMinutesMinimum,
            Config.SystemNotificationsMinIntervalMinutesMaximum);
    }

    private bool ValidateSystemNotificationsDraft(bool focusError = true)
    {
        if (HasSystemNotificationQuietHoursStartError)
        {
            _firstInvalidInput = SystemNotificationQuietHoursStartInput;
            return FinishFieldValidation(focusError);
        }
        if (HasSystemNotificationQuietHoursEndError)
        {
            _firstInvalidInput = SystemNotificationQuietHoursEndInput;
            return FinishFieldValidation(focusError);
        }
        return true;
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> SystemNotificationNumericFields()
    {
        yield return (SystemNotificationsMinIntervalMinutesInput, SystemNotificationsMinIntervalMinutes,
            SystemNotificationsMinIntervalMinutesLabel, Texts.T("settings.unitMinutes"),
            Config.SystemNotificationsMinIntervalMinutesMinimum, Config.SystemNotificationsMinIntervalMinutesMaximum, true);
    }

    private static readonly string[] SystemNotificationHelpProperties =
    [
        nameof(SystemNotificationsMinIntervalMinutesHelp)
    ];

    private void NotifySystemNotificationsHelpChanged() => Raise(SystemNotificationHelpProperties);

    private static readonly string[] SystemNotificationTextProperties =
    [
        nameof(SystemNotificationsHeading),
        nameof(SystemNotificationsHint),
        nameof(SystemNotifyDownloadsLabel),
        nameof(SystemNotifyDownloadsHint),
        nameof(SystemNotifyImportsLabel),
        nameof(SystemNotifyImportsHint),
        nameof(SystemNotifyExportsLabel),
        nameof(SystemNotifyExportsHint),
        nameof(SystemNotificationsOnlyWhenInBackgroundLabel),
        nameof(SystemNotificationsOnlyWhenInBackgroundHint),
        nameof(SystemNotificationsMinIntervalMinutesLabel),
        nameof(SystemNotificationsMinIntervalMinutesHint),
        nameof(SystemNotificationsMinIntervalMinutesHelp),
        nameof(SystemNotificationQuietHoursEnabledLabel),
        nameof(SystemNotificationQuietHoursEnabledHint),
        nameof(SystemNotificationQuietHoursStartLabel),
        nameof(SystemNotificationQuietHoursStartHint),
        nameof(SystemNotificationQuietHoursEndLabel),
        nameof(SystemNotificationQuietHoursEndHint)
    ];

    private void RaiseSystemNotificationsTextsChanged() =>
        Raise(SystemNotificationTextProperties.Concat(SystemNotificationQuietHoursDerivedProperties));
}
