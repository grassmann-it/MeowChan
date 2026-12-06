using System;

namespace MeowChan;

public partial class Config
{
    internal const int PhotoHashManifestCacheMiBDefault = 64;
    internal const int PhotoHashManifestCacheMiBMinimum = 8;
    internal const int PhotoHashManifestCacheMiBMaximum = 512;

    internal const int PhotoHashManifestCacheViewsDefault = 256;
    internal const int PhotoHashManifestCacheViewsMinimum = 16;
    internal const int PhotoHashManifestCacheViewsMaximum = 4096;

    internal const int PhotoHashMemoEntriesDefault = 131_072;
    internal const int PhotoHashMemoEntriesMinimum = 1024;
    internal const int PhotoHashMemoEntriesMaximum = 1_048_576;

    internal const int PhotoHashPassIntervalSecondsDefault = 30;
    internal const int PhotoHashPassIntervalSecondsMinimum = 5;
    internal const int PhotoHashPassIntervalSecondsMaximum = 3600;

    internal const int PhotoHashCandidateBatchSizeDefault = 128;
    internal const int PhotoHashCandidateBatchSizeMinimum = 16;
    internal const int PhotoHashCandidateBatchSizeMaximum = 2048;

    internal const int PhotoHashPreviewParallelismDefault = 4;
    internal const int PhotoHashPreviewParallelismMinimum = 1;
    internal const int PhotoHashPreviewParallelismMaximum = 16;

    public bool PhotoHashEnabled { get; set; }
    public bool PhotoHashVideoPostersEnabled { get; set; }
    public int PhotoHashDistance { get; set; } = 8;
    public int PhotoHashMaxResults { get; set; } = 100;
    public int PhotoHashCpuPercent { get; set; } = 50;
    public int PhotoHashParallelism { get; set; } = 1;
    public int PhotoHashFileMiB { get; set; } = 32;
    public int PhotoHashMegapixels { get; set; } = 24;
    public int PhotoHashDecodeMiB { get; set; } = 32;
    public int PhotoHashCacheMiB { get; set; } = 64;
    internal const int PhotoHashStartupDefault = 300, PhotoHashStartupMin = 0, PhotoHashStartupMax = 600;
    internal const int PhotoHashBatchDefault = 128, PhotoHashBatchMin = 1, PhotoHashBatchMax = 512;
    internal const int PhotoHashFailuresDefault = 4096, PhotoHashFailuresMin = 1, PhotoHashFailuresMax = 32768;
    public int PhotoHashStartupSeconds { get; set; } = PhotoHashStartupDefault;
    public int PhotoHashBatchSize { get; set; } = PhotoHashBatchDefault;
    public int PhotoHashFailureEntries { get; set; } = PhotoHashFailuresDefault;

    public int PhotoHashManifestCacheMiB { get; set; } = PhotoHashManifestCacheMiBDefault;
    public int PhotoHashManifestCacheViews { get; set; } = PhotoHashManifestCacheViewsDefault;
    public int PhotoHashMemoEntries { get; set; } = PhotoHashMemoEntriesDefault;
    public int PhotoHashPassIntervalSeconds { get; set; } = PhotoHashPassIntervalSecondsDefault;
    public int PhotoHashCandidateBatchSize { get; set; } = PhotoHashCandidateBatchSizeDefault;
    public int PhotoHashPreviewParallelism { get; set; } = PhotoHashPreviewParallelismDefault;

    internal readonly record struct PhotoHashOptions(bool Enabled, int Distance, int MaxResults, int CpuPercent,
        int Parallelism, int FileMiB, int Megapixels, int DecodeMiB, int CacheMiB,
        int StartupSeconds = PhotoHashStartupDefault, int BatchSize = PhotoHashBatchDefault,
        int FailureEntries = PhotoHashFailuresDefault, bool VideoPostersEnabled = false,
        int ManifestCacheMiB = PhotoHashManifestCacheMiBDefault, int ManifestCacheViews = PhotoHashManifestCacheViewsDefault,
        int MemoEntries = PhotoHashMemoEntriesDefault, int PassIntervalSeconds = PhotoHashPassIntervalSecondsDefault,
        int CandidateBatchSize = PhotoHashCandidateBatchSizeDefault, int PreviewParallelism = PhotoHashPreviewParallelismDefault)
    {
        internal PhotoHashOptions Clamped() => new(Enabled, Math.Clamp(Distance, 0, 64), Math.Clamp(MaxResults, 1, 500),
            Math.Clamp(CpuPercent, 5, 100), Math.Clamp(Parallelism, 1, 2), Math.Clamp(FileMiB, 1, 64),
            Math.Clamp(Megapixels, 1, 40), Math.Clamp(DecodeMiB, 8, 128), Math.Clamp(CacheMiB, 8, 512),
            Math.Clamp(StartupSeconds, PhotoHashStartupMin, PhotoHashStartupMax),
            Math.Clamp(BatchSize, PhotoHashBatchMin, PhotoHashBatchMax),
            Math.Clamp(FailureEntries, PhotoHashFailuresMin, PhotoHashFailuresMax), VideoPostersEnabled,
            Math.Clamp(ManifestCacheMiB, PhotoHashManifestCacheMiBMinimum, PhotoHashManifestCacheMiBMaximum),
            Math.Clamp(ManifestCacheViews, PhotoHashManifestCacheViewsMinimum, PhotoHashManifestCacheViewsMaximum),
            Math.Clamp(MemoEntries, PhotoHashMemoEntriesMinimum, PhotoHashMemoEntriesMaximum),
            Math.Clamp(PassIntervalSeconds, PhotoHashPassIntervalSecondsMinimum, PhotoHashPassIntervalSecondsMaximum),
            Math.Clamp(CandidateBatchSize, PhotoHashCandidateBatchSizeMinimum, PhotoHashCandidateBatchSizeMaximum),
            Math.Clamp(PreviewParallelism, PhotoHashPreviewParallelismMinimum, PhotoHashPreviewParallelismMaximum));

        internal long MaxFileBytes => FileMiB * 1048576L;
        internal long MaxPixels => Megapixels * 1_000_000L;
        internal long DecodeBytes => DecodeMiB * 1048576L;
        internal long ManifestCacheBytes => ManifestCacheMiB * 1048576L;
    }

    internal PhotoHashOptions GetPhotoHashOptions() => new(PhotoHashEnabled, PhotoHashDistance, PhotoHashMaxResults,
        PhotoHashCpuPercent, PhotoHashParallelism, PhotoHashFileMiB, PhotoHashMegapixels, PhotoHashDecodeMiB, PhotoHashCacheMiB,
        PhotoHashStartupSeconds, PhotoHashBatchSize, PhotoHashFailureEntries, PhotoHashVideoPostersEnabled,
        PhotoHashManifestCacheMiB, PhotoHashManifestCacheViews, PhotoHashMemoEntries,
        PhotoHashPassIntervalSeconds, PhotoHashCandidateBatchSize, PhotoHashPreviewParallelism);

    internal void SetPhotoHashOptions(PhotoHashOptions options)
    {
        PhotoHashEnabled = options.Enabled;
        PhotoHashVideoPostersEnabled = options.VideoPostersEnabled;
        PhotoHashDistance = options.Distance;
        PhotoHashMaxResults = options.MaxResults;
        PhotoHashCpuPercent = options.CpuPercent;
        PhotoHashParallelism = options.Parallelism;
        PhotoHashFileMiB = options.FileMiB;
        PhotoHashMegapixels = options.Megapixels;
        PhotoHashDecodeMiB = options.DecodeMiB;
        PhotoHashCacheMiB = options.CacheMiB;
        PhotoHashStartupSeconds = options.StartupSeconds;
        PhotoHashBatchSize = options.BatchSize;
        PhotoHashFailureEntries = options.FailureEntries;
        PhotoHashManifestCacheMiB = options.ManifestCacheMiB;
        PhotoHashManifestCacheViews = options.ManifestCacheViews;
        PhotoHashMemoEntries = options.MemoEntries;
        PhotoHashPassIntervalSeconds = options.PassIntervalSeconds;
        PhotoHashCandidateBatchSize = options.CandidateBatchSize;
        PhotoHashPreviewParallelism = options.PreviewParallelism;
    }
}
