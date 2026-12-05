using System;
using System.Runtime.InteropServices;

namespace MeowChan.Desktop;

/// <summary>
/// Requests a background collection and releases unused native heap pages on Linux while the window stays hidden.
/// </summary>
internal static class HiddenMemoryTrim
{
    private static int _postBurstRunning;
    private static long _runs;
    private static long _postBurstRuns;
    private static volatile bool _nativeTrimUnavailable;

    internal static long Runs => Interlocked.Read(ref _runs);
    internal static long PostBurstRuns => Interlocked.Read(ref _postBurstRuns);

    internal static bool Run(Func<bool> canTrim)
    {
        if (!canTrim()) return false;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
        if (canTrim()) TrimNativeHeap();
        Interlocked.Increment(ref _runs);
        return true;
    }

    /// <summary>
    /// Schedules LOH compaction for the next natural Gen2 collection and releases unused native heap pages.
    /// </summary>
    internal static void RequestPostBurstTrim()
    {
        if (Interlocked.CompareExchange(ref _postBurstRunning, 1, 0) != 0) return;
        ThreadPool.UnsafeQueueUserWorkItem(static _ =>
        {
            try { RunPostBurstTrim(); }
            catch (Exception) { }
            finally { Volatile.Write(ref _postBurstRunning, 0); }
        }, null);
    }

    internal static void RunPostBurstTrim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        TrimNativeHeap();
        Interlocked.Increment(ref _postBurstRuns);
    }

    private static void TrimNativeHeap()
    {
        if (!OperatingSystem.IsLinux() || _nativeTrimUnavailable) return;
        try { _ = MallocTrim(0); }
        // Some C libraries do not provide malloc_trim.
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            _nativeTrimUnavailable = true;
        }
    }

    [DllImport("libc", EntryPoint = "malloc_trim", ExactSpelling = true)]
    private static extern int MallocTrim(nuint pad);
}
