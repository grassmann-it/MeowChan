using System;
using System.Threading;

namespace MeowChan.Storage;

internal enum MediaReadLane
{
    Unclassified, Receipt, Legacy, FolderAndPhotoHash, OriginalSha, Image, Poster, NativeInput, NativeStaging, Catalog, ArchivePagerEstimate
}

internal readonly record struct MediaReadTotals(long Receipt, long Legacy, long FolderAndPhotoHash, long OriginalSha,
    long Image, long Poster, long NativeInput, long NativeStaging, long Catalog, long ArchivePagerEstimate)
{
    internal MediaReadTotals Since(MediaReadTotals previous) => new(
        Receipt - previous.Receipt, Legacy - previous.Legacy, FolderAndPhotoHash - previous.FolderAndPhotoHash,
        OriginalSha - previous.OriginalSha, Image - previous.Image, Poster - previous.Poster, NativeInput - previous.NativeInput,
        NativeStaging - previous.NativeStaging, Catalog - previous.Catalog, ArchivePagerEstimate - previous.ArchivePagerEstimate);
}

/// <summary>Process totals. Counts bytes at measured read boundaries, independently of admission and pacing.</summary>
internal static class MediaReadAttribution
{
    private static readonly long[] Bytes = new long[Enum.GetValues<MediaReadLane>().Length];

    internal static void Record(MediaReadLane lane, long bytes)
    {
        if (lane != MediaReadLane.Unclassified && bytes > 0) Interlocked.Add(ref Bytes[(int)lane], bytes);
    }

    private static long Read(MediaReadLane lane) => Interlocked.Read(ref Bytes[(int)lane]);

    internal static MediaReadTotals Capture() => new(
        Read(MediaReadLane.Receipt), Read(MediaReadLane.Legacy), Read(MediaReadLane.FolderAndPhotoHash), Read(MediaReadLane.OriginalSha),
        Read(MediaReadLane.Image), Read(MediaReadLane.Poster), Read(MediaReadLane.NativeInput), Read(MediaReadLane.NativeStaging),
        Read(MediaReadLane.Catalog), Read(MediaReadLane.ArchivePagerEstimate));
}
