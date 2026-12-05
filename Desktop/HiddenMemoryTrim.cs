using System;
using System.Collections.Generic;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// Returns memory to the operating system once the main window has been hidden (tray, minimized) for the configured
/// release delay. Releasing previews and derived page data only frees them inside the process: the background
/// collector does not compact, so half-empty heap regions stay committed, and the native allocator keeps freed pixel
/// buffers in its arenas. One compacting collection and, on Linux, one trim of the native heap hand that memory back.
/// The desktop requests it from a hidden window after preview release or a quiet period following download work.
/// </summary>
internal static class HiddenMemoryTrim
{
    private static int _running;
    private static int _postBurstRunning;
    private static long _runs;
    private static long _postBurstRuns;
    private static long _databaseTrimInvocations;
    private static volatile bool _nativeTrimUnavailable;
    private static readonly object s_databaseTrimLock = new();
    private static readonly List<Action> s_databaseTrimCallbacks = [];

    /// <summary>Completed trims (tests, diagnostics).</summary>
    internal static long Runs => Interlocked.Read(ref _runs);

    /// <summary>Completed non-blocking post-burst trims (tests, diagnostics).</summary>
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

    /// <summary>Starts one trim on a worker thread. A request while one is running is dropped.</summary>
    internal static void Request()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        ThreadPool.UnsafeQueueUserWorkItem(static _ =>
        {
            try { Run(); }
            catch (Exception) { } // Returning memory is an optimization; a failure must not reach the timer or the shell.
            finally { Volatile.Write(ref _running, 0); }
        }, null);
    }

    /// <summary>
    /// Non-blocking post-burst memory return safe while the window is visible: schedules LOH compaction for the
    /// next natural Gen2 collection and trims Linux native malloc arenas without pausing managed UI threads.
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

    internal static void Run()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Previews whose owners were dropped without an explicit dispose free their native pixels here.
        GC.WaitForPendingFinalizers();
        TrimDatabaseCaches();
        TrimNativeHeap();
        Interlocked.Increment(ref _runs);
    }

    internal static void RunPostBurstTrim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        TrimDatabaseCaches();
        TrimNativeHeap();
        Interlocked.Increment(ref _postBurstRuns);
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
        // Another C library (musl) has no such call; the managed heap was still compacted.
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            _nativeTrimUnavailable = true;
        }
    }

    [DllImport("libc", EntryPoint = "malloc_trim", ExactSpelling = true)]
    private static extern int MallocTrim(nuint pad);
}
