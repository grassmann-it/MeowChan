using System;

namespace MeowChan;

public partial class Config
{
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

    internal readonly record struct PhotoHashOptions(bool Enabled, int Distance, int MaxResults, int CpuPercent,
        int Parallelism, int FileMiB, int Megapixels, int DecodeMiB, int CacheMiB,
        int StartupSeconds, int BatchSize, int FailureEntries, bool VideoPostersEnabled)
    {
        internal PhotoHashOptions Clamped() => new(Enabled, Math.Clamp(Distance, 0, 64), Math.Clamp(MaxResults, 1, 500),
            Math.Clamp(CpuPercent, 5, 100), Math.Clamp(Parallelism, 1, 2), Math.Clamp(FileMiB, 1, 64),
            Math.Clamp(Megapixels, 1, 40), Math.Clamp(DecodeMiB, 8, 128), Math.Clamp(CacheMiB, 8, 512),
            Math.Clamp(StartupSeconds, PhotoHashStartupMin, PhotoHashStartupMax),
            Math.Clamp(BatchSize, PhotoHashBatchMin, PhotoHashBatchMax),
            Math.Clamp(FailureEntries, PhotoHashFailuresMin, PhotoHashFailuresMax), VideoPostersEnabled);

        internal long MaxFileBytes => FileMiB * 1048576L;
        internal long MaxPixels => Megapixels * 1_000_000L;
        internal long DecodeBytes => DecodeMiB * 1048576L;
    }

    internal PhotoHashOptions GetPhotoHashOptions() => new(PhotoHashEnabled, PhotoHashDistance, PhotoHashMaxResults,
        PhotoHashCpuPercent, PhotoHashParallelism, PhotoHashFileMiB, PhotoHashMegapixels, PhotoHashDecodeMiB, PhotoHashCacheMiB,
        PhotoHashStartupSeconds, PhotoHashBatchSize, PhotoHashFailureEntries, PhotoHashVideoPostersEnabled);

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
    }
}
