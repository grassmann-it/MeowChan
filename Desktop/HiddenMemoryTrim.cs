using System;
using System.Collections.Generic;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// Requests a background collection and releases unused native heap pages on Linux while the window stays hidden.
/// </summary>
internal static class HiddenMemoryTrim
{
    private static int _running;
    private static long _runs;
    private static long _postBurstRuns;
    private static long _databaseTrimInvocations;
    private static volatile bool _nativeTrimUnavailable;
    private static readonly object s_databaseTrimLock = new();
    private static readonly List<Action> s_databaseTrimCallbacks = [];

    internal static long Runs => Interlocked.Read(ref _runs);
    internal static long PostBurstRuns => Interlocked.Read(ref _postBurstRuns);

    /// <summary>Database cache-shrink passes run across registered profile leases (tests, diagnostics).</summary>
    internal static long DatabaseTrimInvocations => Interlocked.Read(ref _databaseTrimInvocations);

    /// <summary>
    /// Registers a best-effort SQLite cache-shrink callback invoked right before native heap trimming so freed
    /// SQLite page-cache slabs can be returned to the OS by <c>malloc_trim(0)</c>.
    /// </summary>
    internal static void RegisterDatabaseTrim(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (s_databaseTrimLock)
        {
            if (!s_databaseTrimCallbacks.Contains(callback))
                s_databaseTrimCallbacks.Add(callback);
        }
    }

    internal static void UnregisterDatabaseTrim(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (s_databaseTrimLock) s_databaseTrimCallbacks.Remove(callback);
    }

    internal static bool Run(Func<bool> canTrim) => Run(canTrim, SkiaMemoryPolicy.PurgeAllCaches, TrimNativeHeap);

    internal static bool Run(Func<bool> canTrim, Action purgeSkiaCaches, Action trimNativeHeap)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return false;
        try
        {
            if (!canTrim()) return false;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
            if (canTrim()) purgeSkiaCaches();
            if (canTrim()) TrimDatabaseCaches();
            if (canTrim()) trimNativeHeap();
            Interlocked.Increment(ref _runs);
            return true;
        }
        finally { Volatile.Write(ref _running, 0); }
    }

    /// <summary>
    /// Schedules LOH compaction for the next natural Gen2 collection and releases unused native heap pages.
    /// </summary>
    internal static void RequestPostBurstTrim()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        ThreadPool.UnsafeQueueUserWorkItem(static _ =>
        {
            try { RunPostBurstTrim(); }
            catch (Exception) { }
            finally { Volatile.Write(ref _running, 0); }
        }, null);
    }

    internal static void RunPostBurstTrim()
    {
        CollectAndTrim();
        Interlocked.Increment(ref _postBurstRuns);
    }

    private static void CollectAndTrim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Native buffers owned by finalized HTTP/TLS, SQLite or preview handles are freed here before trimming arenas.
        GC.WaitForPendingFinalizers();
        TrimDatabaseCaches();
        TrimNativeHeap();
    }

    private static void TrimDatabaseCaches()
    {
        Action[] callbacks;
        lock (s_databaseTrimLock)
        {
            if (s_databaseTrimCallbacks.Count == 0) return;
            callbacks = s_databaseTrimCallbacks.ToArray();
        }
        foreach (Action callback in callbacks)
        {
            try { callback(); }
            catch (Exception) { } // Returning SQLite cache memory is an optimization; a failure must not stop heap trim.
        }
        Interlocked.Increment(ref _databaseTrimInvocations);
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
