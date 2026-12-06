using System;
using MeowChan.Booru;

namespace MeowChan;

public partial class Config
{
    internal const int BooruWatcherIntervalMinutesDefault = DanbooruWatcherSchedulerOptions.DefaultIntervalMinutes;
    internal const int BooruWatcherIntervalMinutesMinimum = 60;
    internal const int BooruWatcherIntervalMinutesMaximum = 10080;

    public int BooruWatcherIntervalMinutes { get; set; } = BooruWatcherIntervalMinutesDefault;

    internal int ClampedBooruWatcherIntervalMinutes() => Math.Clamp(BooruWatcherIntervalMinutes,
        BooruWatcherIntervalMinutesMinimum, BooruWatcherIntervalMinutesMaximum);
}
