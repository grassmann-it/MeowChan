using System;
using MeowChan.Downloader;

namespace MeowChan;

public partial class Config
{
    internal const int DownloadAttemptsPerFileDefault = DownloadRetryPolicy.AttemptsDefault;
    internal const int DownloadAttemptsPerFileMinimum = DownloadRetryPolicy.AttemptsMinimum;
    internal const int DownloadAttemptsPerFileMaximum = DownloadRetryPolicy.AttemptsMaximum;
    internal const int DownloadFirstRetryMinutesDefault = DownloadRetryPolicy.FirstDelayDefault;
    internal const int DownloadLaterRetryMinutesDefault = DownloadRetryPolicy.LaterDelayDefault;
    internal const int DownloadRetryMinutesMinimum = DownloadRetryPolicy.DelayMinimum;
    internal const int DownloadRetryMinutesMaximum = DownloadRetryPolicy.DelayMaximum;

    public int DownloadAttemptsPerFile { get; set; } = DownloadAttemptsPerFileDefault;
    public int DownloadFirstRetryMinutes { get; set; } = DownloadFirstRetryMinutesDefault;
    public int DownloadLaterRetryMinutes { get; set; } = DownloadLaterRetryMinutesDefault;
    public int DownloadNotFoundRetries { get; set; } = DownloadRetryPolicy.NotFoundRetriesDefault;

    internal DownloadRetryPolicy GetDownloadRetryPolicy() =>
        new(DownloadAttemptsPerFile, DownloadFirstRetryMinutes, DownloadLaterRetryMinutes, DownloadNotFoundRetries);

    private void ClampDownloadRetrySettings()
    {
        DownloadAttemptsPerFile = Math.Clamp(DownloadAttemptsPerFile, DownloadAttemptsPerFileMinimum, DownloadAttemptsPerFileMaximum);
        DownloadFirstRetryMinutes = Math.Clamp(DownloadFirstRetryMinutes, DownloadRetryMinutesMinimum, DownloadRetryMinutesMaximum);
        DownloadLaterRetryMinutes = Math.Clamp(DownloadLaterRetryMinutes, DownloadRetryMinutesMinimum, DownloadRetryMinutesMaximum);
        DownloadNotFoundRetries = Math.Clamp(DownloadNotFoundRetries, DownloadRetryPolicy.NotFoundRetriesMinimum, DownloadRetryPolicy.NotFoundRetriesMaximum);
    }

    private void CopyDownloadRetrySettings(Config source)
    {
        DownloadAttemptsPerFile = source.DownloadAttemptsPerFile;
        DownloadFirstRetryMinutes = source.DownloadFirstRetryMinutes;
        DownloadLaterRetryMinutes = source.DownloadLaterRetryMinutes;
        DownloadNotFoundRetries = source.DownloadNotFoundRetries;
    }
}
