using System;
using System.Runtime.InteropServices;

namespace MeowChan.Desktop;

/// <summary>
/// Requests a background collection and releases unused native heap pages on Linux while the window stays hidden.
/// </summary>
internal static class HiddenMemoryTrim
{
    private static volatile bool _nativeTrimUnavailable;

    internal static bool Run(Func<bool> canTrim)
    {
        if (!canTrim()) return false;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
        if (OperatingSystem.IsLinux() && !_nativeTrimUnavailable && canTrim())
        {
            try { _ = MallocTrim(0); }
            // Some C libraries do not provide malloc_trim.
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                _nativeTrimUnavailable = true;
            }
        }
        return true;
    }

    [DllImport("libc", EntryPoint = "malloc_trim", ExactSpelling = true)]
    private static extern int MallocTrim(nuint pad);
}
