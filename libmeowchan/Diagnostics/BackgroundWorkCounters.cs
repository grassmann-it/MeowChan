using System;
using System.Threading;

namespace MeowChan.Diagnostics;

/// <summary>
/// Process-wide totals of the background work that dominated start and idle disk reads, for the per-minute
/// performance log of the desktop host: files and bytes read by the background recheck lane (renewals, first
/// receipts) and by the deferred legacy-target lane, first checks of watches, and archive captures. Counting is a few
/// interlocked additions per file or check; reading never blocks a writer.
/// </summary>
internal sealed class BackgroundWorkCounters
{
    /// <summary>The counters the library records into and the desktop host logs.</summary>
    internal static BackgroundWorkCounters Shared { get; } = new();

    private long _recheckFiles, _recheckBytes, _legacyTargetFiles, _legacyTargetBytes, _firstChecks, _captures, _captureBytes;

    /// <summary>A background recheck finished; <paramref name="bytes"/> is what it read (zero when it never read the file).</summary>
    internal void AddRecheck(long bytes)
    {
        Interlocked.Increment(ref _recheckFiles);
        Interlocked.Add(ref _recheckBytes, Math.Max(0L, bytes));
    }

    /// <summary>The deferred legacy-target lane measured one saved file of <paramref name="bytes"/>.</summary>
    internal void AddLegacyTarget(long bytes)
    {
        Interlocked.Increment(ref _legacyTargetFiles);
        Interlocked.Add(ref _legacyTargetBytes, Math.Max(0L, bytes));
    }

    /// <summary>A watch started its first check of this monitoring run (restored, new or restarted).</summary>
    internal void AddFirstCheck() => Interlocked.Increment(ref _firstChecks);

    /// <summary>
    /// An archive capture committed; <paramref name="bytes"/> approximates the stored thread content it read back
    /// (characters of the captured posts).
    /// </summary>
    internal void AddCapture(long bytes)
    {
        Interlocked.Increment(ref _captures);
        Interlocked.Add(ref _captureBytes, Math.Max(0L, bytes));
    }

    internal BackgroundWorkTotals Read() => new(Interlocked.Read(ref _recheckFiles), Interlocked.Read(ref _recheckBytes),
        Interlocked.Read(ref _legacyTargetFiles), Interlocked.Read(ref _legacyTargetBytes), Interlocked.Read(ref _firstChecks),
        Interlocked.Read(ref _captures), Interlocked.Read(ref _captureBytes));
}

internal readonly record struct BackgroundWorkTotals(long RecheckFiles, long RecheckBytes, long LegacyTargetFiles,
    long LegacyTargetBytes, long FirstChecks, long Captures, long CaptureBytes)
{
    /// <summary>The work done between <paramref name="earlier"/> and this reading.</summary>
    internal BackgroundWorkTotals Since(BackgroundWorkTotals earlier) => new(RecheckFiles - earlier.RecheckFiles,
        RecheckBytes - earlier.RecheckBytes, LegacyTargetFiles - earlier.LegacyTargetFiles,
        LegacyTargetBytes - earlier.LegacyTargetBytes, FirstChecks - earlier.FirstChecks, Captures - earlier.Captures,
        CaptureBytes - earlier.CaptureBytes);
}
