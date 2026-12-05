using System;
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
    private static long _runs;
    private static volatile bool _nativeTrimUnavailable;

    /// <summary>Completed trims (tests, diagnostics).</summary>
    internal static long Runs => Interlocked.Read(ref _runs);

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

    internal static void Run()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Previews whose owners were dropped without an explicit dispose free their native pixels here.
        GC.WaitForPendingFinalizers();
        if (OperatingSystem.IsLinux() && !_nativeTrimUnavailable)
        {
            try { _ = MallocTrim(0); }
            // Another C library (musl) has no such call; the managed heap was still compacted.
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                _nativeTrimUnavailable = true;
            }
        }
        Interlocked.Increment(ref _runs);
    }

    [DllImport("libc", EntryPoint = "malloc_trim", ExactSpelling = true)]
    private static extern int MallocTrim(nuint pad);
}
