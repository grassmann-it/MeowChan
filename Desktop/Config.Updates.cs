using System;

namespace MeowChan;

public partial class Config
{
    internal const int UpdateIntervalDefaultHours = 24;
    internal const int UpdateIntervalMinimumHours = 1;
    internal const int UpdateIntervalMaximumHours = 168;
    internal const int UpdateRetryDefaultMinutes = 60;
    internal const int UpdateRetryMinimumMinutes = 1;
    internal const int UpdateRetryMaximumMinutes = 60;

    public int UpdateIntervalHours { get; set; } = UpdateIntervalDefaultHours;
    public int UpdateRetryMinutes { get; set; } = UpdateRetryDefaultMinutes;

    internal readonly record struct UpdateSchedule(int IntervalHours, int RetryMinutes)
    {
        internal UpdateSchedule Clamped() => new(
            Math.Clamp(IntervalHours, UpdateIntervalMinimumHours, UpdateIntervalMaximumHours),
            Math.Clamp(RetryMinutes, UpdateRetryMinimumMinutes, UpdateRetryMaximumMinutes));
    }

    internal UpdateSchedule GetUpdateSchedule() => new(UpdateIntervalHours, UpdateRetryMinutes);

    private void ValidateUpdateSchedule()
    {
        if (UpdateIntervalHours is < UpdateIntervalMinimumHours or > UpdateIntervalMaximumHours)
            throw new ArgumentOutOfRangeException(nameof(UpdateIntervalHours));
        if (UpdateRetryMinutes is < UpdateRetryMinimumMinutes or > UpdateRetryMaximumMinutes)
            throw new ArgumentOutOfRangeException(nameof(UpdateRetryMinutes));
    }

    internal void SetUpdateSchedule(UpdateSchedule schedule)
    {
        UpdateIntervalHours = schedule.IntervalHours;
        UpdateRetryMinutes = schedule.RetryMinutes;
    }
}
