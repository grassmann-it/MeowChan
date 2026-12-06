using System;

namespace MeowChan;

public partial class Config
{
    internal const int ArchivePageSizeDefault = 50;
    internal const int ArchivePageSizeMinimum = 25;
    internal const int ArchivePageSizeMaximum = 200;

    internal const int ReaderFindMaxPostsDefault = 10_000;
    internal const int ReaderFindMaxPostsMinimum = 1;
    internal const int ReaderFindMaxPostsMaximum = 100_000;

    internal const int ReaderFindMaxHitsDefault = 10_000;
    internal const int ReaderFindMaxHitsMinimum = 1;
    internal const int ReaderFindMaxHitsMaximum = 100_000;

    internal const int ReaderFindMaxTextMiBDefault = 16;
    internal const int ReaderFindMaxTextMiBMinimum = 1;
    internal const int ReaderFindMaxTextMiBMaximum = 64;

    public int ArchivePageSize { get; set; } = ArchivePageSizeDefault;
    public int ReaderFindMaxPosts { get; set; } = ReaderFindMaxPostsDefault;
    public int ReaderFindMaxHits { get; set; } = ReaderFindMaxHitsDefault;
    public int ReaderFindMaxTextMiB { get; set; } = ReaderFindMaxTextMiBDefault;

    internal readonly record struct ArchiveLimitsOptions(
        int ArchivePageSize,
        int ReaderFindMaxPosts,
        int ReaderFindMaxHits,
        int ReaderFindMaxTextMiB)
    {
        internal ArchiveLimitsOptions Clamped() => new(
            Math.Clamp(ArchivePageSize, ArchivePageSizeMinimum, ArchivePageSizeMaximum),
            Math.Clamp(ReaderFindMaxPosts, ReaderFindMaxPostsMinimum, ReaderFindMaxPostsMaximum),
            Math.Clamp(ReaderFindMaxHits, ReaderFindMaxHitsMinimum, ReaderFindMaxHitsMaximum),
            Math.Clamp(ReaderFindMaxTextMiB, ReaderFindMaxTextMiBMinimum, ReaderFindMaxTextMiBMaximum));

        internal MeowChan.Desktop.ReaderFindLimits ToReaderFindLimits() =>
            new(ReaderFindMaxPosts, ReaderFindMaxHits, ReaderFindMaxTextMiB * 1024L * 1024L);
    }

    internal ArchiveLimitsOptions GetArchiveLimitsOptions() =>
        new(ArchivePageSize, ReaderFindMaxPosts, ReaderFindMaxHits, ReaderFindMaxTextMiB);

    internal void SetArchiveLimitsOptions(ArchiveLimitsOptions options)
    {
        ArchivePageSize = options.ArchivePageSize;
        ReaderFindMaxPosts = options.ReaderFindMaxPosts;
        ReaderFindMaxHits = options.ReaderFindMaxHits;
        ReaderFindMaxTextMiB = options.ReaderFindMaxTextMiB;
    }
}
