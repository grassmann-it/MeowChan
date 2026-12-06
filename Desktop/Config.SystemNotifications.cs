using System;
using MeowChan.Desktop.Feedback;

namespace MeowChan;

public partial class Config
{
    public bool SystemNotifyDownloads { get; set; } = true;
    public bool SystemNotifyImports { get; set; } = true;
    public bool SystemNotifyExports { get; set; } = true;
    public bool SystemNotificationQuietHoursEnabled { get; set; }
    public string SystemNotificationQuietHoursStart { get; set; } = SystemNotificationQuietHoursStartDefault;
    public string SystemNotificationQuietHoursEnd { get; set; } = SystemNotificationQuietHoursEndDefault;
    public int SystemNotificationsMaxPerMinute { get; set; } = SystemNotificationsMaxPerMinuteDefault;

    internal const int SystemNotificationsMaxPerMinuteDefault = SystemNotificationSettings.DefaultMaxPerMinute;
    internal const int SystemNotificationsMaxPerMinuteMinimum = SystemNotificationSettings.MinMaxPerMinute;
    internal const int SystemNotificationsMaxPerMinuteMaximum = SystemNotificationSettings.MaxMaxPerMinute;
    internal const string SystemNotificationQuietHoursStartDefault = SystemNotificationSettings.DefaultQuietHoursStart;
    internal const string SystemNotificationQuietHoursEndDefault = SystemNotificationSettings.DefaultQuietHoursEnd;

    private void ValidateSystemNotificationSettings()
    {
        if (SystemNotificationsMaxPerMinute is < SystemNotificationsMaxPerMinuteMinimum or > SystemNotificationsMaxPerMinuteMaximum)
            throw new ArgumentOutOfRangeException(nameof(SystemNotificationsMaxPerMinute),
                "SystemNotificationsMaxPerMinute must be between " + SystemNotificationsMaxPerMinuteMinimum + " and " + SystemNotificationsMaxPerMinuteMaximum + ".");
        if (!SystemNotificationSchedule.TryParseTime(SystemNotificationQuietHoursStart, out _))
            throw new ArgumentOutOfRangeException(nameof(SystemNotificationQuietHoursStart),
                "SystemNotificationQuietHoursStart must be a valid 24-hour time (HH:mm).");
        if (!SystemNotificationSchedule.TryParseTime(SystemNotificationQuietHoursEnd, out _))
            throw new ArgumentOutOfRangeException(nameof(SystemNotificationQuietHoursEnd),
                "SystemNotificationQuietHoursEnd must be a valid 24-hour time (HH:mm).");
    }

    private void NormalizeLoadedSystemNotificationSettings()
    {
        SystemNotificationsMaxPerMinute = Math.Clamp(SystemNotificationsMaxPerMinute,
            SystemNotificationsMaxPerMinuteMinimum, SystemNotificationsMaxPerMinuteMaximum);
        SystemNotificationQuietHoursStart = SystemNotificationSchedule.NormalizeTime(
            SystemNotificationQuietHoursStart, SystemNotificationQuietHoursStartDefault);
        SystemNotificationQuietHoursEnd = SystemNotificationSchedule.NormalizeTime(
            SystemNotificationQuietHoursEnd, SystemNotificationQuietHoursEndDefault);
    }

    private void CopySystemNotificationSettingsFrom(Config source)
    {
        SystemNotifyDownloads = source.SystemNotifyDownloads;
        SystemNotifyImports = source.SystemNotifyImports;
        SystemNotifyExports = source.SystemNotifyExports;
        SystemNotificationQuietHoursEnabled = source.SystemNotificationQuietHoursEnabled;
        SystemNotificationQuietHoursStart = source.SystemNotificationQuietHoursStart;
        SystemNotificationQuietHoursEnd = source.SystemNotificationQuietHoursEnd;
        SystemNotificationsMaxPerMinute = source.SystemNotificationsMaxPerMinute;
    }
}
