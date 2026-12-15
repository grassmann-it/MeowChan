namespace MeowChan;

using System;
using System.IO;
using MeowChan.Downloader;

public sealed class SessionOptions
{
    public string DownloadPath { get; init; } = string.Empty;
    internal DownloadRootBinding? ConfirmedDownloadRoot { get; init; }
    public TimeSpan RecheckInterval { get; init; } = TimeSpan.FromSeconds(60);
    public int MaxParallelDownloads { get; init; } = 5;
    public int ParallelDownloadsSafetyLimit { get; init; } = DownloadQueue.ProtectiveParallelDownloadsCeiling;
    public int ParallelDownloadsPerSource { get; init; } = DownloadQueue.MaximumParallelDownloadsSafetyLimit;
    /// <summary>Combined download rate in bytes per second; zero means unlimited.</summary>
    public long BandwidthBytesPerSecond { get; init; } = 1024 * 1024;
    public int DownloadAttemptsPerFile { get; init; } = DownloadRetryPolicy.AttemptsDefault;
    public int DownloadFirstRetryMinutes { get; init; } = DownloadRetryPolicy.FirstDelayDefault;
    public int DownloadLaterRetryMinutes { get; init; } = DownloadRetryPolicy.LaterDelayDefault;
    /// <summary>Automatic confirmation retries after a media HTTP 404 or 410. Zero stops on the first response.</summary>
    public int DownloadNotFoundRetries { get; init; } = DownloadRetryPolicy.NotFoundRetriesDefault;

    internal DownloadRetryPolicy GetDownloadRetryPolicy() =>
        new(DownloadAttemptsPerFile, DownloadFirstRetryMinutes, DownloadLaterRetryMinutes, DownloadNotFoundRetries);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(DownloadPath);
        _ = Path.GetFullPath(DownloadPath);
        if (RecheckInterval < TimeSpan.FromSeconds(10) || RecheckInterval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(RecheckInterval), "The recheck interval must be between 10 seconds and the supported timer maximum.");
        if (MaxParallelDownloads <= 0) throw new ArgumentOutOfRangeException(nameof(MaxParallelDownloads));
        if (ParallelDownloadsSafetyLimit is < 1 or > DownloadQueue.MaximumParallelDownloadsSafetyLimit)
            throw new ArgumentOutOfRangeException(nameof(ParallelDownloadsSafetyLimit));
        if (ParallelDownloadsPerSource is < 1 or > DownloadQueue.MaximumParallelDownloadsSafetyLimit)
            throw new ArgumentOutOfRangeException(nameof(ParallelDownloadsPerSource));
        if (BandwidthBytesPerSecond < 0) throw new ArgumentOutOfRangeException(nameof(BandwidthBytesPerSecond));
        GetDownloadRetryPolicy().Validate();
    }
}
