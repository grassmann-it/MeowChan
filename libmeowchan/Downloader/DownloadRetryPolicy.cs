using System;

namespace MeowChan.Downloader;

internal sealed record DownloadRetryPolicy(int Attempts, int FirstDelayMinutes, int LaterDelayMinutes,
    int NotFoundRetries = DownloadRetryPolicy.NotFoundRetriesDefault)
{
    internal const int AttemptsDefault = 3;
    internal const int AttemptsMinimum = 1;
    internal const int AttemptsMaximum = 10;
    internal const int FirstDelayDefault = 1;
    internal const int LaterDelayDefault = 5;
    internal const int DelayMinimum = 1;
    internal const int DelayMaximum = 1440;
    internal const int NotFoundRetriesDefault = 2;
    internal const int NotFoundRetriesMinimum = 0;
    internal const int NotFoundRetriesMaximum = 10;

    internal static readonly DownloadRetryPolicy Default = new(AttemptsDefault, FirstDelayDefault, LaterDelayDefault);

    internal TimeSpan DelayAfter(int attempt) => TimeSpan.FromMinutes(attempt <= 1 ? FirstDelayMinutes : LaterDelayMinutes);

    internal void Validate()
    {
        if (Attempts is < AttemptsMinimum or > AttemptsMaximum)
            throw new ArgumentOutOfRangeException(nameof(SessionOptions.DownloadAttemptsPerFile));
        if (FirstDelayMinutes is < DelayMinimum or > DelayMaximum)
            throw new ArgumentOutOfRangeException(nameof(SessionOptions.DownloadFirstRetryMinutes));
        if (LaterDelayMinutes is < DelayMinimum or > DelayMaximum)
            throw new ArgumentOutOfRangeException(nameof(SessionOptions.DownloadLaterRetryMinutes));
        if (NotFoundRetries is < NotFoundRetriesMinimum or > NotFoundRetriesMaximum)
            throw new ArgumentOutOfRangeException(nameof(SessionOptions.DownloadNotFoundRetries));
    }
}
