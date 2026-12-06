using System;
using MeowChan.Desktop.Feedback;

namespace MeowChan;

public partial class Config
{
    // Off by default: a notification per finished thread was too noisy (dogfooding). Only an explicit choice turns an event kind on.
    public bool SystemNotifyDownloads { get; set; }
    public bool SystemNotifyImports { get; set; }
    public bool SystemNotifyExports { get; set; }
    public bool SystemNotificationsOnlyWhenInBackground { get; set; } = true;
    /// <summary>
    /// Version of the system notification defaults a profile was saved with. A profile without it predates the
    /// "off by default" decision, so its stored event switches were never a deliberate choice (they were the old
    /// default <c>true</c>) and are reset once on load; every later value is an explicit choice and is kept.
    /// </summary>
    public int SystemNotificationDefaultsVersion { get; set; } = SystemNotificationDefaultsVersionCurrent;
    public bool SystemNotificationQuietHoursEnabled { get; set; }
    public string SystemNotificationQuietHoursStart { get; set; } = SystemNotificationQuietHoursStartDefault;
    public string SystemNotificationQuietHoursEnd { get; set; } = SystemNotificationQuietHoursEndDefault;
    public int SystemNotificationsMinIntervalMinutes { get; set; } = SystemNotificationsMinIntervalMinutesDefault;

    internal const int SystemNotificationDefaultsVersionCurrent = 1;
    internal const int SystemNotificationsMinIntervalMinutesDefault = SystemNotificationSettings.DefaultMinIntervalMinutes;
    internal const int SystemNotificationsMinIntervalMinutesMinimum = SystemNotificationSettings.MinMinIntervalMinutes;
    internal const int SystemNotificationsMinIntervalMinutesMaximum = SystemNotificationSettings.MaxMinIntervalMinutes;
    internal const string SystemNotificationQuietHoursStartDefault = SystemNotificationSettings.DefaultQuietHoursStart;
    internal const string SystemNotificationQuietHoursEndDefault = SystemNotificationSettings.DefaultQuietHoursEnd;

    private void ValidateSystemNotificationSettings()
    {
        if (SystemNotificationsMinIntervalMinutes is < SystemNotificationsMinIntervalMinutesMinimum or > SystemNotificationsMinIntervalMinutesMaximum)
            throw new ArgumentOutOfRangeException(nameof(SystemNotificationsMinIntervalMinutes),
                "SystemNotificationsMinIntervalMinutes must be between " + SystemNotificationsMinIntervalMinutesMinimum + " and " + SystemNotificationsMinIntervalMinutesMaximum + ".");
        if (!SystemNotificationSchedule.TryParseTime(SystemNotificationQuietHoursStart, out _))
            throw new ArgumentOutOfRangeException(nameof(SystemNotificationQuietHoursStart),
                "SystemNotificationQuietHoursStart must be a valid 24-hour time (HH:mm).");
        if (!SystemNotificationSchedule.TryParseTime(SystemNotificationQuietHoursEnd, out _))
            throw new ArgumentOutOfRangeException(nameof(SystemNotificationQuietHoursEnd),
                "SystemNotificationQuietHoursEnd must be a valid 24-hour time (HH:mm).");
    }

    /// <summary>Resets the event switches of a profile that never recorded the defaults version (see <see cref="SystemNotificationDefaultsVersion"/>).</summary>
    private void MigrateLoadedSystemNotificationDefaults(bool versionPresent)
    {
        if (!versionPresent)
        {
            SystemNotifyDownloads = false;
            SystemNotifyImports = false;
            SystemNotifyExports = false;
        }
        SystemNotificationDefaultsVersion = SystemNotificationDefaultsVersionCurrent;
    }

    private void NormalizeLoadedSystemNotificationSettings()
    {
        SystemNotificationsMinIntervalMinutes = Math.Clamp(SystemNotificationsMinIntervalMinutes,
            SystemNotificationsMinIntervalMinutesMinimum, SystemNotificationsMinIntervalMinutesMaximum);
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
        SystemNotificationsOnlyWhenInBackground = source.SystemNotificationsOnlyWhenInBackground;
        SystemNotificationDefaultsVersion = source.SystemNotificationDefaultsVersion;
        SystemNotificationQuietHoursEnabled = source.SystemNotificationQuietHoursEnabled;
        SystemNotificationQuietHoursStart = source.SystemNotificationQuietHoursStart;
        SystemNotificationQuietHoursEnd = source.SystemNotificationQuietHoursEnd;
        SystemNotificationsMinIntervalMinutes = source.SystemNotificationsMinIntervalMinutes;
    }
}
